from load import *
from som import *
import astcsim, ev, refit, regproj, sys, time
K,H,W,_=IMS.shape; G=int(sys.argv[3]) if len(sys.argv)>3 else 64
bs=int(sys.argv[1]); betas=[float(b) for b in sys.argv[2].split(',')]
PM=np.concatenate([IMS[...,:3]*IMS[...,3:4],IMS[...,3:4]],-1)
F=PM.transpose(1,2,0,3).reshape(H*W,K*4)
L=np.load(f"L{G}.npy"); uv=np.load(f"uvfull{G}.npy")
def rep(t,R): ps=ev.psnr_all(ev.clampPM(R)); print(t,np.round(ps,2),'mean',round(float(np.mean(ps)),2),flush=True); return float(np.mean(ps))
for beta in betas:
    t=time.time()
    uvr=regproj.reg_project(L,F,uv,H,W,beta,iters=30) if beta>0 else uv
    rep(f'beta{beta} ideal',bilerp(L,uvr))
    uv8=np.round(uvr/(G-1)*255)/255
    dec=astcsim.compress(uv8.reshape(H,W,2),bs,bs,plane2=1).reshape(-1,2)*(G-1)
    rep(f'beta{beta} ASTC{bs}',bilerp(L,dec))
    L2=refit.refit(dec,F,np.ones(H*W),G,L,lam=1e-5); L2=np.round(np.clip(L2,0,1)*255)/255
    rep(f'beta{beta} ASTC{bs} refit',bilerp(L2,dec))
    np.save(f'uvr_{G}_{beta}.npy',uvr); np.save(f'uvrdec_{G}_{beta}_{bs}.npy',dec)
    print(' t',round(time.time()-t))
