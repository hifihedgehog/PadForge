"""The DualShock 3's maps: Regions.png, Detail.jpg, Signs.png and DecalRegions.png.

Its one atlas has its light and its signs painted in. Buttons come before the body in the map, the wells belong to the shell, and the painted light is taken out.
The wells, their arrows, the gaps around the buttons and the letters on the shoulders are drawn from the model's own outlines."""
from families import *
import cv2
from PIL import ImageDraw, ImageFont
import hidden

RING=(11.7,15.6)                                                                                # the flat top of a stick's ring, in millimeters from the stick's middle
SEAM=((-46,19.4),(-38,18.7),(-30,17.1),(-26,15.6),(-22,13.5),(-18,11),(-14,8),(-10,5),(-6,2.1),(-2,-0.4),(2,-2.8),(6,-4.8),(10,-6.1),(12,-6.3),(34,-6.3))      # the seam of a grip: how far back it runs at which height
SMUDGE=(1335,95,1366,137)                                                                       # a dark piece of the atlas in the corner between the digit 4 and the shoulder


def sides(reg,body,pos,nor):
    """Front and back parted in the seam, texel by texel. What clearly looks to the front or to the back belongs there."""
    at=np.array(SEAM,float); X,Y,Z=pos[:,:,0],pos[:,:,1],pos[:,:,2]; ny=nor[:,:,1]/np.maximum(np.linalg.norm(nor,axis=2),1e-6); grip=np.clip((np.abs(X)-37)/6,0,1); h=-6.3*(1-grip)+np.interp(Z,at[:,0],at[:,1])*grip
    out=reg.copy(); k=body&((reg==1)|(reg==2)); out[k]=np.where(ny<-0.72,1,np.where(ny>0.72,2,np.where(Y>h,2,1)))[k]; return out


def make(OUT, printed):
    """Writes the four files into the folder OUT. printed: build.printed, which cuts the signs out of the atlas"""
    F=FAMILIES["DS3"]; N=2048
    ps=[(n,m) for n,m,k in parts("DS3") if k=="body"]; ps.sort(key=lambda p:p[0]=="MainBody"); mesh=dict(ps)
    reg=np.zeros((N,N),np.uint8); part=np.full((N,N),-1,np.int16); pos=np.zeros((N,N,3),np.float32); nor=np.zeros((N,N,3),np.float32)
    for i,(n,m) in enumerate(ps):
        f=np.full((N,N),-1,np.int32); b=np.zeros((N,N,2),np.float32); raster_uv(m.uv[:,:,0].astype(np.float64)*N,m.uv[:,:,1].astype(np.float64)*N,f,b,N,N)
        k=(f>=0)&(part<0); r=region_of("DS3",n,m); f=np.where(k,f,-1); reg[k]=r[f[k]]; part[k]=i; pos[k]=interp(m.v,f,b)[k]; nor[k]=interp(m.vn,f,b)[k]
    names=[n for n,_ in ps]; body=part==names.index("MainBody"); cov=part>=0
    X,Y,Z=pos[:,:,0],pos[:,:,1],pos[:,:,2]; ax=np.abs(X)
    well=body&(reg==1)&(((np.abs(ax-46.4)<7.05)&(np.abs(Z-12.0)<18.9))|((np.abs(ax-46.4)<19.7)&(np.abs(Z-12.0)<7.0)))&(Y<-8)
    seg=np.where(body,np.where(well,3,np.where(reg==1,1,2)),0); hold=np.zeros((N,N),bool)
    for x0,y0,x1,y1 in ((1060,124,1160,190),(496,1504,826,1726)): hold[y0:y1,x0:x1]=True      # the USB port and the label on the rear stay as they are
    hold&=body
    # ---- signs: the two blue words are backsigns, the USB sign and the digits go with SONY
    clean=printed("DS3",OUT); lum=clean.astype(np.float32).sum(2); lum=cv2.medianBlur(np.clip(lum/3,0,255).astype(np.uint8),3).astype(np.float32); lum=cv2.GaussianBlur(lum,(0,0),0.7)
    det=np.full((N,N),128.0,np.float32)
    def mblur(v,w,s): return cv2.GaussianBlur(v*w,(0,0),s)/np.maximum(cv2.GaussianBlur(w,(0,0),s),1e-3)
    def dead(e,by,gain): return np.sign(e)*np.maximum(np.abs(e)-by,0)*gain
    def smooth(e,w,t):
        """Crisp lines stay. The soft shadow beside a line becomes even, and a faint spot that belongs to no line goes."""
        k,lab,st,_=cv2.connectedComponentsWithStats(((np.abs(e)>0.13)&t).astype(np.uint8),connectivity=8); big=np.zeros(k,bool); peak=np.zeros(k); np.maximum.at(peak,lab.ravel(),np.abs(e).ravel())
        long=np.maximum(st[:,cv2.CC_STAT_WIDTH],st[:,cv2.CC_STAT_HEIGHT]); big[1:]=(peak[1:]>0.42)|((long[1:]>45)&(peak[1:]>0.22)); line=big[lab]&(np.abs(e)>0.24)
        core=np.clip(cv2.GaussianBlur(cv2.dilate(line.astype(np.uint8),np.ones((3,3),np.uint8)).astype(np.float32),(0,0),1.3)*1.4,0,1)
        far=cv2.distanceTransform((~(big[lab]&t)).astype(np.uint8),cv2.DIST_L2,5); by=np.clip((16-far)/10,0,1); by=by*by*(3-2*by)
        return core*dead(e,0.07,1.15)+(1-core)*by*dead(mblur(e,w,4.5),0.045,1.15)
    for s in (1,2):
        t=(seg==s)&~hold; w=t.astype(np.float32); med=np.median(lum[t]); a=np.clip(lum,0.5*med,1.8*med)
        fine=lum/np.maximum(mblur(a,w,9),1); wide=lum/np.maximum(mblur(a,w,60),1)
        e=cv2.bilateralFilter(fine.astype(np.float32),7,0.12,3.0)-1; e=smooth(e,w,t); d=np.clip(1+e,0.50,1.04)
        d=np.where(wide<0.45,np.minimum(d,wide),d); det[t]=(128*d)[t]
    # ---- the drawn part, in the front view, 24 pixels to a millimeter
    Q=24; W,H=int(160*Q),int(100*Q)
    def px(x,z): return (np.asarray(x)+80)*Q,(50-np.asarray(z))*Q
    def sil(n):
        m=mesh[n]; im=np.zeros((H,W),np.uint8); x,y=px(m.v[:,:,0],m.v[:,:,2]); P=np.stack([x,y],2)
        for t in np.round(P*16).astype(np.int32): cv2.fillConvexPoly(im,t,255,lineType=cv2.LINE_AA,shift=4)
        return cv2.morphologyEx(im,cv2.MORPH_CLOSE,np.ones((3,3),np.uint8))>127
    high=np.zeros((H,W),np.float32)                                                             # the relief: recessed fields are lower
    def rrect(im,x0,z1,x1,z0,r,v):
        a,b=px(x0,z1); c,d=px(x1,z0); I=Image.fromarray(im); ImageDraw.Draw(I).rounded_rectangle((float(a),float(b),float(c),float(d)),r*Q,fill=v); return np.asarray(I).copy()
    for sx in (-46.4,46.4):
        c=np.zeros((H,W),np.uint8); c=rrect(c,sx-7.05,30.9,sx+7.05,-6.9,0.9,255); c=np.maximum(c,rrect(np.zeros((H,W),np.uint8),sx-19.7,19.0,sx+19.7,5.0,0.9,255)); high-=c/255.0
    for dx,dz in ((0,1),(0,-1),(1,0),(-1,0)):                                                  # the four little arrows
        cx,cz=-46.6+dx*15.6,11.9+dz*15.6; tip=(cx+dx*1.15,cz+dz*1.15); b1=(cx-dx*1.15+dz*2.35,cz-dz*1.15+dx*2.35); b2=(cx-dx*1.15-dz*2.35,cz-dz*1.15-dx*2.35)
        t=np.zeros((H,W),np.uint8); cv2.fillPoly(t,[np.round(np.array([px(*p) for p in (tip,b1,b2)])*16).astype(np.int32)],255,lineType=cv2.LINE_AA,shift=4); high-=0.8*t/255.0
    g=cv2.GaussianBlur(high,(0,0),0.13*Q); gz=-cv2.Sobel(g,cv2.CV_32F,0,1,ksize=3)*Q/8; gx=cv2.Sobel(g,cv2.CV_32F,1,0,ksize=3)*Q/8        # slope per mm, upward and to the right
    rel=1-np.clip((0.95*gz-0.30*gx)*0.115,-0.20,0.34)                                          # light comes from above and a little from the left
    gap=np.ones((H,W),np.float32)
    def ring(n,a,b,dark=0.10):
        nonlocal gap
        s=sil(n); d=cv2.distanceTransform((~s).astype(np.uint8),cv2.DIST_L2,5)/Q; v=np.clip((d-a)/(b-a),0,1); v=v*v*(3-2*v); gap=np.minimum(gap,dark+(1-dark)*v)
    for n in ("DPadUp","DPadDown","DPadLeft","DPadRight"): ring(n,0.42,0.80)
    for n in ("B1","B2","B3","B4"): ring(n,0.22,0.55)
    for n in ("Back","Start"): ring(n,0.22,0.55)
    ring("Special",0.20,0.50)
    draw=rel*gap; near=cv2.GaussianBlur((gap<0.995).astype(np.float32),(0,0),0.5*Q)
    def at(im):
        x,y=px(X,Z); return cv2.remap(im.astype(np.float32),x.astype(np.float32),y.astype(np.float32),cv2.INTER_AREA if False else cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
    small=cv2.GaussianBlur(draw,(0,0),0.045*Q); D=at(small)
    det[well]=(128*D)[well]
    plate=body&(reg==1)&~well&(Y<-8)&(((np.abs(ax-14.0)<6.2)&(np.abs(Z-11.65)<4.4))|(np.hypot(X,Z-2.8)<7.2))     # around SELECT, START and the PS button
    edge=np.minimum(np.minimum(6.2-np.abs(ax-14.0),4.4-np.abs(Z-11.65)),9); edge=np.maximum(edge,7.2-np.hypot(X,Z-2.8)); mix=np.clip(edge/1.2,0,1)
    det[plate]=(det*(1-mix)+128*D*mix)[plate]
    # around a field the plate is plain, and a stick's ring has one shade all the way round
    past=np.maximum(np.minimum(np.maximum(np.abs(ax-46.4)-7.05,np.abs(Z-12.0)-18.9),np.maximum(np.abs(ax-46.4)-19.7,np.abs(Z-12.0)-7.0)),0); front=body&(reg==1)&(Y<-8)
    for n in ("Joystick-Left-Ring","Joystick-Right-Ring"):
        v=mesh[n].v.reshape(-1,3); cx,cz=(v[:,0].min()+v[:,0].max())/2,(v[:,2].min()+v[:,2].max())/2; far=np.hypot(X-cx,Z-cz)
        past=np.where(front&(far<RING[1]+0.4),9,past); t=front&(far<RING[1])&(far>RING[0]); mix=np.clip((RING[1]-far)/0.8,0,1)*np.clip((far-RING[0])/0.5,0,1)
        det[t]=(128*mix+det*(1-mix))[t]
    mix=np.clip((2.6-past)/0.8,0,1); t=front&~well&(mix>0); det[t]=(128*mix+det*(1-mix))[t]
    rim=body&(reg==1)&~well&(Y<-8)&(at((np.abs(rel-1)>0.02).astype(np.float32))>0.02); det[rim]=(128*D)[rim]
    # ---- L and R on the shoulders, pressed into the plastic
    font=ImageFont.truetype("C:/Windows/Fonts/arial.ttf",27*8)
    for ch,cx,cy in (("L",297,645),("R",1053,644)):
        I=Image.new("L",(64*8,64*8)); d=ImageDraw.Draw(I); bb=d.textbbox((0,0),ch,font=font); d.text((32*8-(bb[0]+bb[2])/2,32*8-(bb[1]+bb[3])/2),ch,fill=255,font=font)
        h=cv2.GaussianBlur(np.asarray(I).astype(np.float32)/255,(0,0),5.0); s=cv2.Sobel(h,cv2.CV_32F,0,1,ksize=3)+0.35*cv2.Sobel(h,cv2.CV_32F,1,0,ksize=3); s=cv2.resize(s,(64,64),interpolation=cv2.INTER_AREA); s=s/np.abs(s).max()
        y0,x0=cy-32,cx-32; t=body[y0:y0+64,x0:x0+64]&(reg[y0:y0+64,x0:x0+64]==1); a=det[y0:y0+64,x0:x0+64]; m=np.asarray(I.resize((64,64),Image.LANCZOS))/255.0; a[t]=(128*(1-0.34*np.clip(s,0,1)+0.16*np.clip(-s,0,1)-0.10*m))[t]
    for n in set(names)-{"MainBody"}:
        t=part==names.index(n)
        if not t.any(): continue
        v=lum[t]; ref=np.percentile(v,60); det[t]=np.clip(128*lum/max(ref,1),0,136 if n.endswith("StickClick") else 200)[t]          # the stem of a stick is no lighter than its cap
    t=reg==11; det[t]=np.clip(128+(det[t]-128)*0.30,96,146)                                     # the disc of the PS button is smooth
    x0,y0,x1,y1=SMUDGE; q=np.clip(det[y0:y1,x0:x1]+.5,0,255).astype(np.uint8); m=cv2.dilate((q<100).astype(np.uint8),np.ones((3,3),np.uint8)); det[y0:y1,x0:x1]=np.where(m>0,cv2.inpaint(q,m,4,cv2.INPAINT_TELEA),det[y0:y1,x0:x1])
    reg=sides(reg,body,pos,nor); reg[hold]=0; reg2,idx,k=widen(reg,cov); det=np.where(k,det[idx[0],idx[1]],128); det=np.where(reg2==0,128,det); reg2,det=hidden.through("DS3",reg2,det)
    Image.fromarray(reg2).save(OUT+"/Regions.png",optimize=True); Image.fromarray(np.clip(det+.5,0,255).astype(np.uint8)).save(OUT+"/Detail.jpg",quality=94,optimize=True)
    print({NAMES[r]:int((reg==r).sum()) for r in np.unique(reg)})
