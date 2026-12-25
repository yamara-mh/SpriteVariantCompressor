from load import *
from som import train_som, bilerp
from scipy.spatial import cKDTree
from scipy import ndimage
import numpy as np
K,H,W,_=IMS.shape
PM=np.concatenate([IMS[...,:3]*IMS[...,3:4],IMS[...,3:4]],-1)  # K,H,W,4
F=PM.transpose(1,2,0,3).reshape(H*W,K,4)
anyA=(IMS[...,3]>0).any(0).ravel()
def detect(tau=0.15,G=16):
    masks=np.zeros((K,H*W),bool); res=np.zeros((K,H*W))
    idx=np.where(anyA)[0]
    for k in range(K):
        others=[j for j in range(K) if j!=k]
        Xo=F[idx][:,others].reshape(len(idx),-1)
        L=train_som(Xo,np.ones(len(idx)),G=G,iters=15,sigma1=0.6)
        bmu=cKDTree(L.reshape(-1,Xo.shape[1])).query(Xo)[1]
        xk=F[idx][:,k]
        med=np.zeros((G*G,4))
        for n in np.unique(bmu):
            med[n]=np.median(xk[bmu==n],0)
        r=np.abs(xk-med[bmu]).max(1)
        res[k,idx]=r
        masks[k,idx]=r>tau
    return masks,res
def clean(m,minsize=8,dil=2):
    m=m.reshape(H,W)
    lab,n=ndimage.label(m)
    sizes=ndimage.sum(m,lab,range(1,n+1))
    keep=np.isin(lab,np.where(sizes>=minsize)[0]+1)
    return ndimage.binary_dilation(keep,iterations=dil)
if __name__=='__main__':
    masks,res=detect()
    from PIL import Image
    out=[]
    for k in range(K):
        c=clean(masks[k]); print(NAMES[k],'raw',masks[k].sum(),'clean',c.sum())
        out.append(c)
    np.save('decomask.npy',np.stack(out))
    im=np.concatenate([o.astype(np.uint8)*255 for o in out],1)
    Image.fromarray(im).save('/tmp/deco.png')
