import numpy as np
def comp(img,bg):
    a=img[...,3:4]; return img[...,:3]*a+bg*(1-a)
def psnr_comp(orig,rec):
    reg=(orig[...,3]>0)|(rec[...,3]>0)
    ps=[]
    for bg in (0.0,0.5,1.0):
        e=((comp(orig,bg)-comp(rec,bg))**2)[reg].mean(); ps.append(10*np.log10(1/e))
    return float(np.mean(ps))
