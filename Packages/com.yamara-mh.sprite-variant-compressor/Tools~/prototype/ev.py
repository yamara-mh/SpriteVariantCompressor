import numpy as np
from load import *
def psnr_pm(Fk_rec, k):
    # Fk_rec: H,W,4 premultiplied recon; compare composite vs original
    o=IMS[k]; oa=o[...,3:4]; opm=o[...,:3]*oa
    ra=np.clip(Fk_rec[...,3:4],0,1); rpm=np.clip(Fk_rec[...,:3],0,1)
    reg=(o[...,3]>0)|(Fk_rec[...,3]>0.5/255)
    ps=[]
    for bg in (0.0,0.5,1.0):
        e=(((opm+bg*(1-oa))-(rpm+bg*(1-ra)))**2)[reg].mean(); ps.append(10*np.log10(1/e))
    return float(np.mean(ps))
def psnr_all(R):  # R: H*W, K*4
    K=IMS.shape[0]; H,W=IMS.shape[1:3]
    Rk=R.reshape(H,W,K,4).transpose(2,0,1,3)
    return [psnr_pm(Rk[k],k) for k in range(K)]
def clampPM(R):
    R=R.copy().reshape(R.shape[0],-1,4)
    a=np.clip(R[...,3:4],0,1); R[...,3:4]=a; R[...,:3]=np.clip(R[...,:3],0,a)
    return R.reshape(R.shape[0],-1)
def errmap(R,k):
    K=IMS.shape[0]; H,W=IMS.shape[1:3]
    Rk=R.reshape(H,W,K,4)[:,:,k]
    o=IMS[k]; oa=o[...,3:4]; opm=o[...,:3]*oa
    return np.sqrt((((opm+0.5*(1-oa))-(Rk[...,:3]+0.5*(1-Rk[...,3:4])))**2).mean(-1))
