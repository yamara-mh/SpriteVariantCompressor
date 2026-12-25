from load import *
from som import bilerp
import wsom, refit, astcsim, ev, numpy as np, time, sys
from PIL import Image
K,H,W,_=IMS.shape; G=32; bs=int(sys.argv[1]) if len(sys.argv)>1 else 6
T=14; CELL=16
PM=np.concatenate([IMS[...,:3]*IMS[...,3:4],IMS[...,3:4]],-1)
X=PM.transpose(1,2,0,3).reshape(H*W,K,4)
deco=np.load('decomask.npy')  # K,H,W
tx=(W+T-1)//T; ty=(H+T-1)//T
tiles=np.zeros((K,ty,tx),bool)
for k in range(K):
    for j in range(ty):
        for i in range(tx):
            tiles[k,j,i]=deco[k,j*T:(j+1)*T,i*T:(i+1)*T].any()
print('overlay tiles per variant',tiles.sum((1,2)),'total',tiles.sum())
Wt=np.ones((H*W,K))
for k in range(K):
    m=np.repeat(np.repeat(tiles[k],T,0),T,1)[:H,:W]
    Wt[m.ravel(),k]=0
anyA=(IMS[...,3]>0).any(0).ravel()
t=time.time()
tr=np.where(anyA)[0]
Xtr=np.concatenate([X[tr],np.zeros((2000,K,4))]); Wtr=np.concatenate([Wt[tr],np.ones((2000,K))])
L=wsom.train(Xtr,Wtr,G=G); print('som',time.time()-t)
uv=wsom.project(L,X,Wt); print('proj',time.time()-t)
uv=wsom.smooth(L,X,Wt,uv,H,W,1e-4); print('smooth',time.time()-t)
uv8=np.round(uv/(G-1)*255)/255
dec=astcsim.compress(uv8.reshape(H,W,2),bs,bs,plane2=1).reshape(-1,2)*(G-1)
Xf=X.reshape(H*W,-1)
L2=np.zeros_like(L)
for k in range(K):
    Lk=refit.refit(dec,Xf[:,k*4:k*4+4],Wt[:,k]+1e-6,G,L[...,k*4:k*4+4],lam=1e-5)
    L2[...,k*4:k*4+4]=Lk
L2=np.round(np.clip(L2,0,1)*255)/255
R=bilerp(L2,dec).reshape(H*W,K,4)
print('base only',np.round(ev.psnr_all(ev.clampPM(R.reshape(H*W,-1))),2))
# overlay: original straight RGBA per tile, ASTC4x4 sim on an atlas
nt=int(tiles.sum()); cols=int(np.ceil(np.sqrt(nt))); rows=int(np.ceil(nt/cols))
atlas=np.zeros((rows*CELL,cols*CELL,4)); slots=[]
pad=np.pad(IMS,((0,0),(1,T+1),(1,T+1),(0,0)),mode='edge')
n=0
for k in range(K):
    for j in range(ty):
        for i in range(tx):
            if not tiles[k,j,i]: continue
            r_,c_=divmod(n,cols)
            atlas[r_*CELL:(r_+1)*CELL,c_*CELL:(c_+1)*CELL]=pad[k,j*T:j*T+CELL,i*T:i*T+CELL]
            slots.append((k,j,i,r_,c_)); n+=1
adec=astcsim.compress(atlas,4,4,plane2=3)
for (k,j,i,r_,c_) in slots:
    blk=adec[r_*CELL+1:r_*CELL+1+T,c_*CELL+1:c_*CELL+1+T]
    y0,x0=j*T,i*T; hh=min(T,H-y0); ww=min(T,W-x0)
    b=blk[:hh,:ww]
    pm=np.concatenate([b[...,:3]*b[...,3:4],b[...,3:4]],-1)
    Rk=R.reshape(H,W,K,4)
    Rk[y0:y0+hh,x0:x0+ww,k]=pm
psn=ev.psnr_all(ev.clampPM(R.reshape(H*W,-1)))
size_idx=None
print('with overlay',np.round(psn,2),'mean',round(float(np.mean(psn)),2),'atlas',atlas.shape,'bytes',(atlas.shape[0]//4)*(atlas.shape[1]//4)*16)
def comp(pm): a=np.clip(pm[...,3:4],0,1); return np.clip(pm[...,:3],0,a)+0.5*(1-a)
ys,xs=slice(150,225),slice(130,215); o=comp(PM[0]); RR=R.reshape(H,W,K,4)
r=comp(RR[:,:,0]); print('local amber',10*np.log10(1/((o[ys,xs]-r[ys,xs])**2).mean()))
crops=[np.concatenate([comp(PM[k])[ys,xs],comp(RR[:,:,k])[ys,xs]],0) for k in (0,2)]
ys2,xs2=slice(260,340),slice(370,450)
crops+= [np.concatenate([comp(PM[k])[ys2,xs2],comp(RR[:,:,k])[ys2,xs2]],0) for k in (0,1)]
crops=[c[:150] if c.shape[0]>150 else c for c in crops]
hmin=min(c.shape[0] for c in crops)
im=np.concatenate([c[:hmin] for c in crops],1)
Image.fromarray((np.clip(im,0,1)*255).astype(np.uint8)).resize((im.shape[1]*3,im.shape[0]*3),Image.NEAREST).save('/tmp/ov.png')
