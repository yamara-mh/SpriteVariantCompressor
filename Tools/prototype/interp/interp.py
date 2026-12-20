import numpy as np
from PIL import Image

def load(p):
    a=np.asarray(Image.open(p).convert('RGBA')).astype(np.float64)/255
    a[...,:3]*=a[...,3:4]; return a  # premultiplied

def kern(name):
    if name=='bilinear': return 1,lambda x: np.maximum(0,1-abs(x))
    if name=='catmull':
        def k(x):
            x=abs(x); return np.where(x<1,1.5*x**3-2.5*x**2+1,np.where(x<2,-0.5*x**3+2.5*x**2-4*x+2,0))
        return 2,k
    if name.startswith('lanczos'):
        a=int(name[-1])
        return a,lambda x: np.where(abs(x)<a,np.sinc(x)*np.sinc(x/a),0)

def upmat(n,N,name):
    """N x n matrix: output N samples from n texels (texel centers), clamp edges"""
    r,k=kern(name); M=np.zeros((N,n)); s=n/N
    for o in range(N):
        p=(o+0.5)*s-0.5; f=int(np.floor(p))
        for t in range(f-r+1,f+r+1):
            w=k(p-t)
            M[o,min(max(t,0),n-1)]+=w
    M/=M.sum(1,keepdims=True); return M

def up_linear(X,N,Mx,My): return np.einsum('ij,jkc,lk->ilc',My,X,Mx,optimize=True)

def fit(Y,n,m,name):
    H,W=Y.shape[:2]; My=upmat(m,H,name); Mx=upmat(n,W,name)
    return np.einsum('ij,jkc,lk->ilc',np.linalg.pinv(My),Y,np.linalg.pinv(Mx),optimize=True),Mx,My

def area(Y,n,m):
    H,W=Y.shape[:2]
    # box-filter matrix
    def A(N,n):
        M=np.zeros((n,N))
        for i in range(n):
            a,b=i*N/n,(i+1)*N/n
            for j in range(int(a),int(np.ceil(b))):
                M[i,j]=min(b,j+1)-max(a,j)
        return M/M.sum(1,keepdims=True)
    return np.einsum('ij,jkc,lk->ilc',A(H,m),Y,A(W,n),optimize=True)

def clampPM(X):
    X=X.copy(); X[...,3]=np.clip(X[...,3],0,1); X[...,:3]=np.clip(X[...,:3],0,X[...,3:4]); return X

def easu(X,W,H):
    h,w=X.shape[:2]
    oy,ox=np.mgrid[0:H,0:W]
    px=(ox+0.5)*w/W-0.5; py=(oy+0.5)*h/H-0.5
    fx=np.floor(px).astype(int); fy=np.floor(py).astype(int); tx=px-fx; ty=py-fy
    def T(dx,dy): return X[np.clip(fy+dy,0,h-1),np.clip(fx+dx,0,w-1)]
    taps={'b':(0,-1),'c':(1,-1),'e':(-1,0),'f':(0,0),'g':(1,0),'h':(2,0),'i':(-1,1),'j':(0,1),'k':(1,1),'l':(2,1),'n':(0,2),'o':(1,2)}
    C={k:T(*v) for k,v in taps.items()}
    L={k:0.5*c[...,0]+c[...,1]+0.5*c[...,2] for k,c in C.items()}
    dx=np.zeros((H,W)); dy=np.zeros((H,W)); ln=np.zeros((H,W))
    for (A,B,Cc,D,E),wt in [(('b','e','f','g','j'),(1-tx)*(1-ty)),(('c','f','g','h','k'),tx*(1-ty)),(('f','i','j','k','n'),(1-tx)*ty),(('g','j','k','l','o'),tx*ty)]:
        lA,lB,lC,lD,lE=L[A],L[B],L[Cc],L[D],L[E]
        dc=lD-lC; cb=lC-lB; lx=np.maximum(abs(dc),abs(cb)); dX=lD-lB
        lx=np.clip(abs(dX)/np.maximum(lx,1e-8),0,1)**2
        ec=lE-lC; ca=lC-lA; ly=np.maximum(abs(ec),abs(ca)); dY=lE-lA
        ly=np.clip(abs(dY)/np.maximum(ly,1e-8),0,1)**2
        dx+=dX*wt; dy+=dY*wt; ln+=(lx+ly)*wt
    r=dx*dx+dy*dy; zro=r<1/32768; rs=1/np.sqrt(np.where(zro,1,r))
    dx=np.where(zro,1,dx*rs); dy=np.where(zro,0,dy*rs)
    ln=(ln*0.5)**2
    st=(dx*dx+dy*dy)/np.maximum(abs(dx),abs(dy))
    l2x=1+(st-1)*ln; l2y=1-0.5*ln
    lob=0.5+((1/4-0.04)-0.5)*ln; clp=1/lob
    acc=np.zeros((H,W,4)); aw=np.zeros((H,W))
    for k,(ox_,oy_) in taps.items():
        offx=ox_-tx; offy=oy_-ty
        vx=(offx*dx+offy*dy)*l2x; vy=(-offx*dy+offy*dx)*l2y
        d2=np.minimum(vx*vx+vy*vy,clp)
        wB=(2/5*d2-1)**2; wA=(lob*d2-1)**2
        wt=(25/16*wB-(25/16-1))*wA
        acc+=C[k]*wt[...,None]; aw+=wt
    out=acc/aw[...,None]
    mn=np.minimum(np.minimum(C['f'],C['g']),np.minimum(C['j'],C['k']))
    mx=np.maximum(np.maximum(C['f'],C['g']),np.maximum(C['j'],C['k']))
    return np.clip(out,mn,mx)

def psnr(A,B,mask=None):
    d=(A-B)**2
    if mask is not None: d=d[mask]
    return 10*np.log10(1/max(d.mean(),1e-12))

def lab(X):
    a=np.maximum(X[...,3:4],1e-6); c=np.clip(X[...,:3]/a,0,1)
    c=np.where(c<=0.04045,c/12.92,((c+0.055)/1.055)**2.4)
    M=np.array([[0.4124,0.3576,0.1805],[0.2126,0.7152,0.0722],[0.0193,0.1192,0.9505]])
    xyz=c@M.T/np.array([0.9505,1,1.089])
    f=np.where(xyz>0.008856,np.cbrt(xyz),7.787*xyz+16/116)
    L=116*f[...,1]-16; aa=500*(f[...,0]-f[...,1]); bb=200*(f[...,1]-f[...,2])
    return np.stack([L,aa,bb],-1)
def dE(A,B):
    # premultiplied comparison: color diff weighted by alpha + alpha diff
    al=np.minimum(A[...,3],B[...,3])
    return np.sqrt(((lab(A)-lab(B))**2).sum(-1))*al+abs(A[...,3]-B[...,3])*100
