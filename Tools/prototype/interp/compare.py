# 補間 (バイリニア・Catmull-Rom・Lanczos 2/3・FSR 1 EASU) で縮小した絵を引き伸ばしたときの画質 (PSNR) と、8x8 のうち ΔE 2 以内に収まる割合を比べる。
# 使い方: python compare.py
import sys,glob,time,numpy as np
from interp import *
import os; R=os.path.join(os.path.dirname(__file__), '../../../Assets')
imgs={'top':R+'/TestImages/SymTopBadges/'+__import__('os').listdir(R+'/TestImages/SymTopBadges')[0],'jacket':R+'/Art/jacket_amber.png','hat':R+'/TestImages/AsymHatBadges/hat_1.png','pants':R+'/TestImages/SymPants/pants_1.png','sticker':R+'/TestImages/QuadSymSticker/qsticker_1.png'}
for name,p in imgs.items():
    Y=load(p); H,W=Y.shape[:2]; mask=Y[...,3]>0.02
    print(f'== {name} {W}x{H}')
    for s in (0.75,0.5,0.25):
        n,m=max(2,round(W*s)),max(2,round(H*s))
        row=[]
        fits={}
        for k in ('bilinear','catmull','lanczos2','lanczos3'):
            X,Mx,My=fit(Y,n,m,k); X=clampPM(X); fits[k]=X
            U=clampPM(up_linear(X,None,Mx,My)); row.append((k,U))
        A=area(Y,n,m)
        for src in ('area','lanczos2'):
            Xs=A if src=='area' else fits['lanczos2']
            t=time.time(); U=clampPM(easu(Xs,W,H)); row.append(('easu<'+src,U))
        out=[]
        for k,U in row:
            d=dE(U,Y); 
            # 8x8 tiles fully inside: fraction with max dE<=2
            hb,wb=H//8,W//8; t=d[:hb*8,:wb*8].reshape(hb,8,wb,8).max((1,3)); tm=mask[:hb*8,:wb*8].reshape(hb,8,wb,8).any((1,3))
            out.append(f'{k}:{psnr(U,Y,mask):.2f}dB/{(t[tm]<=2).mean()*100:.0f}%')
        print(f' s={s}: '+'  '.join(out))
