import numpy as np, glob
from PIL import Image
import os
FS=sorted(glob.glob(os.path.join(os.path.dirname(os.path.abspath(__file__)),'..','..','Samples~','JacketDemo','Art','*.png')))
NAMES=[f.split('/')[-1][:-4] for f in FS]
IMS=np.stack([np.array(Image.open(f).convert('RGBA')) for f in FS]).astype(np.float32)/255.0  # K,H,W,4
A=IMS[0,...,3]
