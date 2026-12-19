from load import *
import astcsim, metric, time, sys
bs=int(sys.argv[1]) if len(sys.argv)>1 else 8
res=[]
for k in range(len(IMS)):
    t=time.time()
    dec=astcsim.compress(IMS[k],bs,bs,plane2=3)
    p=metric.psnr_comp(IMS[k],dec); res.append(p)
    np.save(f'base_astc{bs}_{k}.npy',dec)
    print(NAMES[k],'ASTC%dx%d sim PSNR(composite)'%(bs,bs),round(p,2),'t',round(time.time()-t,1),flush=True)
print('mean',np.mean(res))
