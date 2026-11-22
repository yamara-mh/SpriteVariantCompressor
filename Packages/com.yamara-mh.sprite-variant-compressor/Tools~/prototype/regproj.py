import numpy as np
from som import bilerp
def reg_project(L, X, uv0, H, W, beta, iters=20, wdata=None, h=1e-3):
    G=L.shape[0]
    uv=uv0.copy().reshape(H,W,2)
    Xg=X.reshape(H,W,-1)
    wd=np.ones((H,W)) if wdata is None else wdata.reshape(H,W)
    for it in range(iters):
        f=uv.reshape(-1,2)
        r=bilerp(L,f)-X
        Ju=(bilerp(L,f+[h,0])-bilerp(L,f-[h,0]))/(2*h)
        Jv=(bilerp(L,f+[0,h])-bilerp(L,f-[0,h]))/(2*h)
        wv=wd.reshape(-1)
        a=wv*(Ju*Ju).sum(1); b=wv*(Ju*Jv).sum(1); c=wv*(Jv*Jv).sum(1)
        gu=wv*(Ju*r).sum(1); gv=wv*(Jv*r).sum(1)
        # neighbor term
        P=np.pad(uv,((1,1),(1,1),(0,0)),mode='edge')
        nsum=P[:-2,1:-1]+P[2:,1:-1]+P[1:-1,:-2]+P[1:-1,2:]
        n=4.0
        lap=(n*uv-nsum).reshape(-1,2)
        gu=gu+beta*lap[:,0]; gv=gv+beta*lap[:,1]
        a=a+beta*n+1e-9; c=c+beta*n+1e-9
        det=a*c-b*b
        du=-(c*gu-b*gv)/det; dv=-(-b*gu+a*gv)/det
        step=np.clip(np.stack([du,dv],1),-0.7,0.7)*0.8
        uv=np.clip(f+step,0,G-1).reshape(H,W,2)
    return uv.reshape(-1,2)
