import numpy as np
from PIL import Image
PAD=8
HUES=[0,72,144,216,288]
def load(f):
    a=np.asarray(Image.open(f).convert('RGBA')).astype(np.float32)
    al=np.clip((a[...,3]-8)*255/(253-8),0,255)
    a[...,3]=al
    a[al<=0,:3]=0
    return a
def bbox(a):
    ys,xs=np.where(a[...,3]>0); return xs.min(),ys.min(),xs.max(),ys.max()
def resize(a,w,h):
    # premultiplied lanczos
    pm=a.copy(); pm[...,:3]*=pm[...,3:4]/255
    chans=[np.asarray(Image.fromarray(pm[...,c]).resize((w,h),Image.LANCZOS)) for c in range(4)]
    o=np.stack(chans,-1); o[...,3]=np.clip(o[...,3],0,255)
    al=o[...,3:4]; o[...,:3]=np.where(al>0,np.clip(o[...,:3]*255/np.maximum(al,1e-3),0,255),0)
    return o
def hue(a,deg):
    if deg==0: return a.copy()
    rgb=a[...,:3]/255; mx=rgb.max(-1); mn=rgb.min(-1); d=mx-mn
    h=np.zeros_like(mx)
    r,g,b=rgb[...,0],rgb[...,1],rgb[...,2]
    m=d>1e-6
    hr=((g-b)/np.where(m,d,1))%6; hg=(b-r)/np.where(m,d,1)+2; hb=(r-g)/np.where(m,d,1)+4
    h=np.where(mx==r,hr,np.where(mx==g,hg,hb)); h=np.where(m,h,0)
    h=(h+deg/60.0)%6
    s=np.where(mx>0,d/np.where(mx>0,mx,1),0); v=mx
    c=v*s; x=c*(1-np.abs(h%2-1)); z=np.zeros_like(c)
    i=np.floor(h).astype(int)
    rr=np.choose(i%6,[c,x,z,z,x,c]); gg=np.choose(i%6,[x,c,c,x,z,z]); bb=np.choose(i%6,[z,z,x,c,c,x])
    mm=v-c
    o=a.copy(); o[...,0]=(rr+mm)*255; o[...,1]=(gg+mm)*255; o[...,2]=(bb+mm)*255
    return o
def save(a,path):
    Image.fromarray(np.clip(np.rint(a),0,255).astype(np.uint8),'RGBA').save(path)
def half_lr(a,H):
    x0,y0,x1,y1=bbox(a); cx=int(round((x0+x1+1)/2))
    crop=a[y0-PAD:y1+PAD+1, x0-PAD:cx]
    s=H/crop.shape[0]; w=max(1,int(round(crop.shape[1]*s)))
    hl=resize(crop,w,H); return np.concatenate([hl,hl[:,::-1]],1)
def half_tb(a,H):
    x0,y0,x1,y1=bbox(a); cy=int(round((y0+y1+1)/2))
    crop=a[y0-PAD:cy, x0-PAD:x1+PAD+1]
    s=(H/2)/crop.shape[0]; w=max(1,int(round(crop.shape[1]*s)))
    hh=resize(crop,w,H//2); return np.concatenate([hh,hh[::-1]],0)
def quad(a,H):
    x0,y0,x1,y1=bbox(a); cx=int(round((x0+x1+1)/2)); cy=int(round((y0+y1+1)/2))
    crop=a[y0-PAD:cy, x0-PAD:cx]
    s=(H/2)/crop.shape[0]; w=max(1,int(round(crop.shape[1]*s)))
    q=resize(crop,w,H//2); top=np.concatenate([q,q[:,::-1]],1); return np.concatenate([top,top[::-1]],0)
def whole(a,H):
    x0,y0,x1,y1=bbox(a); crop=a[y0-PAD:y1+PAD+1, x0-PAD:x1+PAD+1]
    s=H/max(crop.shape[:2]); return resize(crop,int(round(crop.shape[1]*s)),int(round(crop.shape[0]*s)))

# ---------------------------------------------------------------- バッジ
def badges(path):
    """2x3 のシートから 6 個のバッジを切り出す (不透明な塊の外接矩形。大きい順に 6 個を、上の段から左→右の順に)。"""
    from scipy import ndimage
    a=load(path)
    lab,n=ndimage.label(a[...,3]>0)
    sl=ndimage.find_objects(lab)
    items=[]
    for i,s in enumerate(sl):
        area=(lab[s]==i+1).sum()
        items.append((area,s,i+1))
    items=sorted(items,key=lambda t:-t[0])[:6]
    items=sorted(items,key=lambda t:(round((t[1][0].start+t[1][0].stop)/2/(a.shape[0]/2)), t[1][1].start))
    out=[]
    for area,s,idx in items:
        crop=a[s].copy(); crop[lab[s]!=idx]=0
        out.append(crop)
    return out

def paste(dst,src,cx,cy,size):
    """src を長い辺 size にして、中心 (cx, cy) にアルファ合成する。"""
    h,w=src.shape[:2]; s=size/max(h,w)
    b=resize(src,max(1,int(round(w*s))),max(1,int(round(h*s))))
    bh,bw=b.shape[:2]; x0=int(round(cx-bw/2)); y0=int(round(cy-bh/2))
    o=dst.copy()
    sa=b[...,3:4]/255; reg=o[y0:y0+bh,x0:x0+bw]
    da=reg[...,3:4]/255
    oa=sa+da*(1-sa)
    rgb=(b[...,:3]*sa+reg[...,:3]*da*(1-sa))/np.maximum(oa,1e-6)
    reg[...,:3]=np.where(oa>0,rgb,0); reg[...,3:4]=oa*255
    return o

# ---------------------------------------------------------------- 作る
if __name__=='__main__':
    import os,sys
    here=os.path.dirname(os.path.abspath(__file__))
    dst=sys.argv[1] if len(sys.argv)>1 else os.path.join(here,'..','..','Assets','TestImages')
    raw=lambda n: os.path.join(here,'raw',n)
    def out(folder,suffix,name,k,img):
        d=os.path.join(dst,folder+suffix); os.makedirs(d,exist_ok=True)
        save(img,os.path.join(d,f'{name}_{k+1}.png'))
    sizes=[(512,''),(342,'_2of3')]
    # 1〜3: 線対称 (左右・上下・上下左右)。色違いは色相だけ変える
    for folder,name,fn,src in [('SymPants','pants',half_lr,'pants.png'),('VSymSticker','vsticker',half_tb,'vsticker.png'),('QuadSymSticker','qsticker',quad,'qsticker.png')]:
        a=load(raw(src))
        for H,suf in sizes:
            base=fn(a,H)
            for k,hd in enumerate(HUES): out(folder,suf,name,k,hue(base,hd))
    bd=badges(raw('badges.png')) if os.path.exists(raw('badges.png')) else None
    # 4: 左右対称なトップスに、色違いごとに別の場所へ小さなバッジ (位置は 512 の高さでの座標・大きさ)
    if bd:
        a=load(raw('top.png'))
        spots=[(225,230,44),(440,235,40),(190,410,42),(360,280,40),(75,360,38)]
        for H,suf in sizes:
            base=half_lr(a,H); f=H/512
            for k,hd in enumerate(HUES):
                img=hue(base,hd); x,y,s=spots[k]
                out("SymTopBadges",suf,"top",k,paste(img,bd[k],x*base.shape[1]/564,y*f,s*f))
    # 5: 左右対称でない帽子に、色違いごとに同じ場所へ違う形のバッジ
    if bd:
        a=load(raw('hat.png'))
        for H,suf in sizes:
            base=whole(a,H); f=base.shape[0]/429
            for k,hd in enumerate(HUES):
                img=hue(base,hd)
                out('AsymHatBadges',suf,'hat',k,paste(img,bd[k],305*f,250*f,78*f))
