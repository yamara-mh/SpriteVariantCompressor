import numpy as np
from scipy.spatial import cKDTree
from som import bilerp
# weighted (per-variant group) SOM / projection. X: N,K,C ; Wt: N,K
def wdist_bmu(P, X, Wt, chunk=4096):
    # P: M,K,C
    M=P.shape[0]; N=X.shape[0]; out=np.zeros(N,int)
    P2=(P**2).sum(-1)  # M,K
    for s in range(0,N,chunk):
        x=X[s:s+chunk]; w=Wt[s:s+chunk]
        # d = sum_k w_k (|x_k|^2 - 2 x_k.P_k + |P_k|^2)
        d=(w*(x**2).sum(-1)).sum(1)[:,None] - 2*np.einsum('nkc,mkc,nk->nm',x,P,w) + w@P2.T
        out[s:s+chunk]=d.argmin(1)
    return out
def train(X,Wt,G=32,iters=25,sigma1=0.6):
    N,K,C=X.shape
    gy,gx=np.mgrid[0:G,0:G]
    coords=np.stack([gx.ravel(),gy.ravel()],1).astype(float)
    # PCA init on weighted-complete rows
    Xf=X.reshape(N,-1); mu=Xf.mean(0); U,S,Vt=np.linalg.svd(Xf[np.random.default_rng(0).choice(N,min(N,20000),replace=False)]-mu,full_matrices=False)
    s=S[:2]/np.sqrt(min(N,20000))
    g=(coords/(G-1))*2-1
    P=(mu+g[:,0:1]*2*s[0]*Vt[0]+g[:,1:2]*2*s[1]*Vt[1]).reshape(G*G,K,C)
    sigma0=G/2
    d2=((coords[:,None]-coords[None])**2).sum(-1)
    for it in range(iters):
        sig=sigma0*(sigma1/sigma0)**(it/(iters-1))
        b=wdist_bmu(P,X,Wt)
        num=np.zeros((G*G,K,C)); den=np.zeros((G*G,K))
        np.add.at(num,b,X*Wt[...,None]); np.add.at(den,b,Wt)
        Hk=np.exp(-d2/(2*sig*sig))
        nn=np.einsum('ij,jkc->ikc',Hk,num); dd=Hk@den
        P=np.where(dd[...,None]>1e-6,nn/np.maximum(dd,1e-9)[...,None],P)
    return P.reshape(G,G,K*C)
def wbilerp(L,uv): return bilerp(L,uv)
def project(L,X,Wt,steps=6,h=1e-3):
    G=L.shape[0]; N,K,C=X.shape
    S=4; ss=np.linspace(0,G-1,(G-1)*S+1); uu,vv=np.meshgrid(ss,ss); cand=np.stack([uu.ravel(),vv.ravel()],1)
    Cn=bilerp(L,cand).reshape(-1,K,C)
    idx=wdist_bmu(Cn,X,Wt); uv=cand[idx].copy()
    Xf=X.reshape(N,-1); wf=np.repeat(Wt,C,1)
    for _ in range(steps):
        r=(bilerp(L,uv)-Xf)*np.sqrt(wf)
        Ju=(bilerp(L,uv+[h,0])-bilerp(L,uv-[h,0]))/(2*h)*np.sqrt(wf); Jv=(bilerp(L,uv+[0,h])-bilerp(L,uv-[0,h]))/(2*h)*np.sqrt(wf)
        a=(Ju*Ju).sum(1)+1e-6;b=(Ju*Jv).sum(1);c=(Jv*Jv).sum(1)+1e-6;gu=(Ju*r).sum(1);gv=(Jv*r).sum(1)
        det=a*c-b*b; st=np.clip(np.stack([-(c*gu-b*gv)/det,-(-b*gu+a*gv)/det],1),-0.5,0.5)
        new=np.clip(uv+st,0,G-1)
        better=(((bilerp(L,new)-Xf)**2)*wf).sum(1)<(r**2).sum(1)
        uv[better]=new[better]
    return uv
def smooth(L,X,Wt,uv0,H,W,beta,iters=30,h=1e-3):
    G=L.shape[0]; N,K,C=X.shape; Xf=X.reshape(N,-1); sw=np.sqrt(np.repeat(Wt,C,1))
    uv=uv0.copy().reshape(H,W,2)
    for _ in range(iters):
        f=uv.reshape(-1,2)
        r=(bilerp(L,f)-Xf)*sw
        Ju=(bilerp(L,f+[h,0])-bilerp(L,f-[h,0]))/(2*h)*sw; Jv=(bilerp(L,f+[0,h])-bilerp(L,f-[0,h]))/(2*h)*sw
        a=(Ju*Ju).sum(1);b=(Ju*Jv).sum(1);c=(Jv*Jv).sum(1);gu=(Ju*r).sum(1);gv=(Jv*r).sum(1)
        P=np.pad(uv,((1,1),(1,1),(0,0)),mode='edge'); lap=(4*uv-P[:-2,1:-1]-P[2:,1:-1]-P[1:-1,:-2]-P[1:-1,2:]).reshape(-1,2)
        gu+=beta*lap[:,0]; gv+=beta*lap[:,1]; a+=4*beta+1e-9; c+=4*beta+1e-9
        det=a*c-b*b; st=np.clip(np.stack([-(c*gu-b*gv)/det,-(-b*gu+a*gv)/det],1),-0.7,0.7)*0.8
        uv=np.clip(f+st,0,G-1).reshape(H,W,2)
    return uv.reshape(-1,2)
