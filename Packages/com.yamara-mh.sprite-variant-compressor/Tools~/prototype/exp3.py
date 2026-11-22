from load import *
from som import *
import astcsim, metric, time, sys
K,H,W,_=IMS.shape
G=int(sys.argv[1]) if len(sys.argv)>1 else 64
PM=np.concatenate([IMS[...,:3]*IMS[...,3:4],IMS[...,3:4]],-1)  # K,H,W,4 premult
F=PM.transpose(1,2,0,3).reshape(H*W,K*4)
m=(A>0).ravel()
# training set: opaque pixels + some zeros
Xtr=np.concatenate([F[m],np.zeros((2000,K*4))]); wtr=np.ones(len(Xtr))
t=time.time(); L=train_som(Xtr,wtr,G=G,iters=25); print('som',time.time()-t)
uv=project(L,F); print('proj',time.time()-t)
np.save(f'L{G}.npy',L); np.save(f'uvfull{G}.npy',uv)
def recon(L,uv):
    R=bilerp(L,uv).reshape(H,W,K,4).transpose(2,0,1,3)
    a=np.clip(R[...,3:4],0,1); rgb=np.where(a>1e-4,R[...,:3]/np.maximum(a,1e-4),0)
    return np.concatenate([np.clip(rgb,0,1),a],-1)
def rep(tag,Rk):
    ps=[metric.psnr_comp(IMS[k],Rk[k]) for k in range(K)]; print(tag,np.round(ps,2),'mean',round(np.mean(ps),2),flush=True)
rep('ideal',recon(L,uv))
uv8=np.round(uv/(G-1)*255)/255
rep('uv8bit',recon(L,uv8*(G-1)))
for bs in [4,5,6]:
    t=time.time()
    dec=astcsim.compress(uv8.reshape(H,W,2),bs,bs,plane2=1).reshape(-1,2)
    np.save(f'uvdec{G}_{bs}.npy',dec)
    rep(f'ASTC{bs}x{bs} LA',recon(L,dec*(G-1)))
