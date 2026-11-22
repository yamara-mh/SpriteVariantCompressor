"""Approximate ASTC LDR encoder/decoder simulator (for estimation only).
Models: 1/2 partitions (real ASTC partition hash), single/dual plane, decimated weight grids,
BISE bit budgets, endpoint/weight quantization. Not bit-exact; meant to be roughly astcenc-'medium'-like or a bit worse."""
import numpy as np
from functools import lru_cache

def hash52(inp):
    M=0xFFFFFFFF
    inp&=M
    inp^=inp>>15; inp=(inp*0xEEDE0891)&M
    inp^=inp>>5; inp=(inp+(inp<<16))&M
    inp^=inp>>7; inp^=inp>>3; inp=(inp^(inp<<6))&M; inp^=inp>>17
    return inp

def select_partition(seed,x,y,z,pc,small):
    if small: x<<=1;y<<=1;z<<=1
    seed+=(pc-1)*1024
    r=hash52(seed)
    s=[(r>>k)&0xF for k in (0,4,8,12,16,20,24,28,18,22,26)]+[((r>>30)|(r<<2))&0xF]
    s=[(v*v)&0xFF for v in s]
    if seed&1: sh1=4 if seed&2 else 5; sh2=6 if pc==3 else 5
    else: sh1=6 if pc==3 else 5; sh2=4 if seed&2 else 5
    sh3=sh1 if seed&0x10 else sh2
    sh=[sh1,sh2,sh1,sh2,sh1,sh2,sh1,sh2,sh3,sh3,sh3,sh3]
    s=[v>>h for v,h in zip(s,sh)]
    a=(s[0]*x+s[1]*y+s[10]*z+(r>>14))&0x3F
    b=(s[2]*x+s[3]*y+s[11]*z+(r>>10))&0x3F
    c=(s[4]*x+s[5]*y+s[8]*z+(r>>6))&0x3F
    d=(s[6]*x+s[7]*y+s[9]*z+(r>>2))&0x3F
    if pc<4: d=0
    if pc<3: c=0
    if a>=b and a>=c and a>=d: return 0
    if b>=c and b>=d: return 1
    if c>=d: return 2
    return 3

@lru_cache(None)
def partition_table(bx,by):
    small=bx*by<31
    T=np.zeros((1024,bx*by),np.int8)
    for seed in range(1024):
        for y in range(by):
            for x in range(bx):
                T[seed,y*bx+x]=select_partition(seed,x,y,0,2,small)
    ok=(T.min(1)!=T.max(1))
    return T[ok]

WR=[2,3,4,5,6,8,10,12,16,20,24,32]
ER=[6,8,10,12,16,20,24,32,40,48,64,80,96,128,160,192,256]
def ise_bits(n,R):
    for base,extra in ((1,0),(3,8/5),(5,7/3)):
        if R%base==0:
            q=R//base
            if q&(q-1)==0:
                nb=int(np.log2(q))
                if base==1: return n*nb
                return n*nb+int(np.ceil(extra*n))
    raise ValueError(R)

@lru_cache(None)
def upsample_matrix(bx,by,gx,gy):
    M=np.zeros((bx*by,gx*gy))
    for y in range(by):
        for x in range(bx):
            fx=x*(gx-1)/(bx-1) if gx>1 else 0; fy=y*(gy-1)/(by-1) if gy>1 else 0
            x0=min(int(fx),max(gx-2,0)); y0=min(int(fy),max(gy-2,0))
            ax=fx-x0; ay=fy-y0
            for (dx,dy,wt) in ((0,0,(1-ax)*(1-ay)),(1,0,ax*(1-ay)),(0,1,(1-ax)*ay),(1,1,ax*ay)):
                xx=min(x0+dx,gx-1); yy=min(y0+dy,gy-1)
                M[y*bx+x,yy*gx+xx]+=wt
    return M, np.linalg.pinv(M)

def q(v,levels):  # v in [0,1]
    return np.round(np.clip(v,0,1)*(levels-1))/(levels-1)

def fit_lines(X,mask):
    # X: B,N,C ; mask: B,N bool (partition membership). returns mean, dir
    m=mask[...,None].astype(np.float64)
    cnt=np.maximum(m.sum(1),1e-9)
    mu=(X*m).sum(1)/cnt
    Xc=(X-mu[:,None])*m
    cov=np.einsum('bnc,bnd->bcd',Xc,Xc)
    d=np.ones((X.shape[0],X.shape[2]))+np.arange(X.shape[2])*0.01
    for _ in range(8):
        d=np.einsum('bcd,bd->bc',cov,d); d/=np.maximum(np.linalg.norm(d,axis=1,keepdims=True),1e-12)
    return mu,d

def encode_config(X, parts, P, dual, plane2, gx, gy, wr, er, bx, by):
    """X: B,N,C in [0,1]. parts: B,N int (0/1). returns decoded B,N,C"""
    B,N,C=X.shape
    M,Mp=upsample_matrix(bx,by,gx,gy)
    out=np.zeros_like(X)
    chans=[c for c in range(C) if not (dual and c==plane2)]
    def plane(Xs, masks):
        W=np.zeros((B,N))
        E0=[];E1=[]
        for p in range(P):
            mk=masks[p]
            mu,d=fit_lines(Xs,mk)
            t=np.einsum('bnc,bc->bn',Xs-mu[:,None],d)
            tmin=np.where(mk,t,1e9).min(1); tmax=np.where(mk,t,-1e9).max(1)
            rng=np.maximum(tmax-tmin,1e-9)
            W=np.where(mk,(t-tmin[:,None])/rng[:,None],W)
        Wg=np.clip(W@Mp.T,0,1); Wg=q(Wg,wr); Wt=Wg@M.T
        res=np.zeros_like(Xs)
        for p in range(P):
            mk=masks[p].astype(np.float64)
            a=((1-Wt)**2*mk).sum(1); b=((1-Wt)*Wt*mk).sum(1); c=(Wt**2*mk).sum(1)
            r0=np.einsum('bn,bnc->bc',(1-Wt)*mk,Xs); r1=np.einsum('bn,bnc->bc',Wt*mk,Xs)
            det=a*c-b*b
            ok=np.abs(det)>1e-9
            mu=(Xs*mk[...,None]).sum(1)/np.maximum(mk.sum(1),1e-9)[:,None]
            e0=np.where(ok[:,None],(c[:,None]*r0-b[:,None]*r1)/np.where(ok,det,1)[:,None],mu)
            e1=np.where(ok[:,None],(-b[:,None]*r0+a[:,None]*r1)/np.where(ok,det,1)[:,None],mu)
            e0=q(e0,er); e1=q(e1,er)
            dec=e0[:,None]*(1-Wt[...,None])+e1[:,None]*Wt[...,None]
            res=np.where(masks[p][...,None],dec,res)
        return res
    masks=[parts==p for p in range(P)]
    out[...,chans]=plane(X[...,chans],masks)
    if dual:
        out[...,[plane2]]=plane(X[...,[plane2]],masks)
    return np.round(out*255)/255

def configs(bx,by,C,P,dual):
    ncem_vals=(2 if C<=2 else 4)  # values per endpoint: L A ->2 ; RGBA ->4
    if C==3: ncem_vals=3
    header={ (1,False):17, (1,True):19, (2,False):29, (2,True):31 }[(P,dual)]
    res=[]
    for gx in range(2,bx+1):
        for gy in range(2,by+1):
            nw=gx*gy*(2 if dual else 1)
            if nw>64: continue
            for wr in WR:
                wb=ise_bits(nw,wr)
                if wb<24 or wb>96: continue
                avail=128-header-wb
                nvals=2*ncem_vals*P
                best=None
                for er in ER:
                    if ise_bits(nvals,er)<=avail: best=er
                if best is None or best<6: continue
                res.append((gx,gy,wr,best))
    # prune dominated: keep for each (gx,gy) all wr
    return res

def compress(img, bx, by, plane2=None, chw=None, verbose=False):
    """img: H,W,C float [0,1]. returns decoded image."""
    H,W,C=img.shape
    Hp=(H+by-1)//by*by; Wp=(W+bx-1)//bx*bx
    pad=np.pad(img,((0,Hp-H),(0,Wp-W),(0,0)),mode='edge')
    X=pad.reshape(Hp//by,by,Wp//bx,bx,C).transpose(0,2,1,3,4).reshape(-1,bx*by,C).astype(np.float64)
    B=X.shape[0]
    chw=np.ones(C) if chw is None else np.asarray(chw)
    # partition choice via 2-means + best table match
    T=partition_table(bx,by)
    mu,d=fit_lines(X,np.ones(X.shape[:2],bool))
    t=np.einsum('bnc,bc->bn',X-mu[:,None],d)
    lab=(t>np.median(t,1,keepdims=True)).astype(np.float64)
    for _ in range(4):
        c0=(X*(1-lab)[...,None]).sum(1)/np.maximum((1-lab).sum(1),1)[:,None]
        c1=(X*lab[...,None]).sum(1)/np.maximum(lab.sum(1),1)[:,None]
        lab=(((X-c1[:,None])**2).sum(-1)<((X-c0[:,None])**2).sum(-1)).astype(np.float64)
    Tf=T.astype(np.float64)
    agree=lab@Tf.T+(1-lab)@(1-Tf).T
    agree=np.maximum(agree,N_:= (bx*by)-agree)
    parts2=T[np.argmax(agree,1)].astype(np.int64)
    parts1=np.zeros((B,bx*by),np.int64)
    best=np.full(B,np.inf); out=np.zeros_like(X)
    modes=[(1,False),(2,False)]
    if plane2 is not None: modes+= [(1,True),(2,True)]
    for P,dual in modes:
        parts=parts1 if P==1 else parts2
        for (gx,gy,wr,er) in configs(bx,by,C,P,dual):
            dec=encode_config(X,parts,P,dual,plane2 if plane2 is not None else 0,gx,gy,wr,er,bx,by)
            e=(((dec-X)**2)*chw).sum((1,2))
            better=e<best
            best=np.where(better,e,best); out[better]=dec[better]
    res=out.reshape(Hp//by,Wp//bx,by,bx,C).transpose(0,2,1,3,4).reshape(Hp,Wp,C)[:H,:W]
    return res.astype(np.float32)
