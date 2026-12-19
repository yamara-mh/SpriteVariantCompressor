import numpy as np
from scipy.spatial import cKDTree
def train_som(X, w, G=32, iters=30, sigma0=None, sigma1=0.6, seed=0):
    rng=np.random.default_rng(seed)
    D=X.shape[1]
    # init via PCA plane
    mu=(X*w[:,None]).sum(0)/w.sum()
    Xc=X-mu
    U,S,Vt=np.linalg.svd(Xc[rng.choice(len(X),min(20000,len(X)),replace=False)],full_matrices=False)
    s=S[:2]/np.sqrt(20000)
    gy,gx=np.mgrid[0:G,0:G]/(G-1)*2-1
    P=mu+ (gx.reshape(-1,1)*s[0]*2*Vt[0] + gy.reshape(-1,1)*s[1]*2*Vt[1])
    coords=np.stack([gx.ravel(),gy.ravel()],1)*(G-1)/2
    if sigma0 is None: sigma0=G/2
    for it in range(iters):
        sig=sigma0*(sigma1/sigma0)**(it/(iters-1))
        bmu=cKDTree(P).query(X)[1]
        # accumulate
        num=np.zeros((G*G,D)); den=np.zeros(G*G)
        np.add.at(num,bmu,X*w[:,None]); np.add.at(den,bmu,w)
        d2=((coords[:,None,:]-coords[None,:,:])**2).sum(-1)
        Hk=np.exp(-d2/(2*sig*sig))
        newP=(Hk@num)/np.maximum(Hk@den,1e-9)[:,None]
        empty=(Hk@den)<1e-6
        P=np.where(empty[:,None],P,newP)
    return P.reshape(G,G,D)

def bilerp(L, uv):
    # L: G,G,D (rows=v, cols=u); uv in grid units [0,G-1]
    G=L.shape[0]
    u=np.clip(uv[:,0],0,G-1); v=np.clip(uv[:,1],0,G-1)
    x0=np.minimum(np.floor(u).astype(int),G-2); y0=np.minimum(np.floor(v).astype(int),G-2)
    fx=(u-x0)[:,None]; fy=(v-y0)[:,None]
    return (L[y0,x0]*(1-fx)*(1-fy)+L[y0,x0+1]*fx*(1-fy)+L[y0+1,x0]*(1-fx)*fy+L[y0+1,x0+1]*fx*fy)

def project(L, X, refine=True):
    G,_,D=L.shape
    P=L.reshape(-1,D)
    # dense sample candidate positions at 4x subgrid for good init
    S=4
    ss=np.linspace(0,G-1,(G-1)*S+1)
    uu,vv=np.meshgrid(ss,ss)
    cand=np.stack([uu.ravel(),vv.ravel()],1)
    C=bilerp(L,cand)
    idx=cKDTree(C).query(X)[1]
    uv=cand[idx].copy()
    if refine:
        # Gauss-Newton few steps
        h=1e-3
        for _ in range(6):
            r=bilerp(L,uv)-X
            Ju=(bilerp(L,uv+[h,0])-bilerp(L,uv-[h,0]))/(2*h)
            Jv=(bilerp(L,uv+[0,h])-bilerp(L,uv-[0,h]))/(2*h)
            a=(Ju*Ju).sum(1)+1e-6; b=(Ju*Jv).sum(1); c=(Jv*Jv).sum(1)+1e-6
            gu=(Ju*r).sum(1); gv=(Jv*r).sum(1)
            det=a*c-b*b
            du=-( c*gu-b*gv)/det; dv=-(-b*gu+a*gv)/det
            step=np.stack([du,dv],1); step=np.clip(step,-0.5,0.5)
            new=np.clip(uv+step,0,G-1)
            better=((bilerp(L,new)-X)**2).sum(1)<(r**2).sum(1)
            uv[better]=new[better]
    return uv
