import numpy as np, scipy.sparse as sp, scipy.sparse.linalg as spl
def bilin_matrix(uv,G):
    u=np.clip(uv[:,0],0,G-1); v=np.clip(uv[:,1],0,G-1)
    x0=np.minimum(np.floor(u).astype(int),G-2); y0=np.minimum(np.floor(v).astype(int),G-2)
    fx=u-x0; fy=v-y0
    N=len(uv); rows=np.repeat(np.arange(N),4)
    cols=np.stack([y0*G+x0,y0*G+x0+1,(y0+1)*G+x0,(y0+1)*G+x0+1],1).ravel()
    vals=np.stack([(1-fx)*(1-fy),fx*(1-fy),(1-fx)*fy,fx*fy],1).ravel()
    return sp.csr_matrix((vals,(rows,cols)),shape=(N,G*G))
def lap(G):
    I=sp.identity(G); D=sp.diags([1,-1],[0,1],shape=(G-1,G))
    Dx=sp.kron(I,D); Dy=sp.kron(D,I)
    return (Dx.T@Dx+Dy.T@Dy)
def refit(uv,X,w,G,L0,lam=1e-4):
    B=bilin_matrix(uv,G)
    Wd=sp.diags(w)
    A=(B.T@Wd@B)+lam*lap(G)+1e-6*sp.identity(G*G)
    rhs=B.T@(w[:,None]*X)+1e-6*L0.reshape(G*G,-1)
    sol=spl.splu(A.tocsc()).solve(rhs)
    return sol.reshape(G,G,-1)
