"""The DualShock 3's maps: Regions.png, Detail.jpg, Signs.png and DecalRegions.png.

Its one atlas has its light and its signs painted in. Buttons come before the body in the map, the wells belong to the shell, and the painted light is taken out.
The wells, their arrows, the gaps around the buttons and the letters on the shoulders are drawn from the model's own outlines."""
from families import *
import cv2
from PIL import ImageDraw, ImageFont
import hidden

RING=(11.7,15.6)                                                                                # the flat top of a stick's ring, in millimeters from the stick's middle
SEAM=((0,-6.3),(98,-6.3),(105,-6.0),(109.4,-4.9),(117.5,-0.5),(125,4.75),(133,10.1),(138,13.3),(143,15.9),(148,18.0),(152.5,19.4),(157,20.2),(161,20.5),(171,21.0),(180,21.0),
      (193.75,20.25),(201,18.75),(208.75,15.0),(213.75,12.1),(220,8.6),(225.6,6.05),(232.5,4.1),(240,1.1),(247.5,-1.4),(255.5,-3.6),(262,-5.25),(269.5,-5.5))      # the seam between the two halves of the body: how far back it runs, by the millimeters along the outline from the middle of the upper edge, the same to both sides
SMUDGE=(1335,95,1366,137)                                                                       # a dark piece of the atlas in the corner between the digit 4 and the shoulder


class Outline:
    """The body's outline seen from the front. Gives for places on the model how far along it they lie, from the middle of the upper edge to the right, and how far from it."""
    Q=12.77                                                                                     # pixels to a millimeter
    def __init__(self,m):
        from scipy.spatial import cKDTree
        v=m.v.reshape(-1,3); self.lo,self.hi=v.min(0),v.max(0); im=np.zeros((int((self.hi[2]-self.lo[2])*self.Q)+9,int((self.hi[0]-self.lo[0])*self.Q)+9),np.uint8)
        for t in np.round(self.px(m.v)*16).astype(np.int32): cv2.fillConvexPoly(im,t,255,shift=4)
        c=max(cv2.findContours(im,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=len)[:,0].astype(np.float64); d=np.r_[0,np.cumsum(np.hypot(*np.diff(np.r_[c,c[:1]],axis=0).T))]/self.Q
        top=self.px(np.array([[0,0,self.hi[2]]]))[0]; self.length=d[-1]; self.s=(d[:-1]-d[:-1][np.argmin(np.hypot(c[:,0]-top[0],c[:,1]-top[1]))])%d[-1]; self.tree=cKDTree(c)
    def px(self,p): return np.stack([(p[...,0]-self.lo[0])*self.Q+4,(self.hi[2]-p[...,2])*self.Q+4],-1)
    def at(self,p): d,i=self.tree.query(self.px(p)); return self.s[i],d/self.Q


def twice(m,N):
    """Texels that two places of the body share: rows, columns, and of each texel the lower one of its two places"""
    o=[]; u=m.uv.astype(np.float64)*N
    for turn in (1,-1):
        f=np.full((N,N),-1,np.int32); b=np.zeros((N,N,2),np.float32); raster_uv(u[::turn,:,0].copy(),u[::turn,:,1].copy(),f,b,N,N); o.append(interp(m.v[::turn],f,b)); cov=f>=0
    y,x=np.nonzero(cov&(np.linalg.norm(o[0]-o[1],axis=2)>3)); a,b=o[0][y,x],o[1][y,x]; return y,x,np.where((a[:,2]<b[:,2])[:,None],a,b)


def seam(reg,det,m,body,pos,nor):
    """Parts front and back in the seam, texel by texel, and repairs the light map along it.
    The table says about where the seam runs, and the thin dark line that the atlas has there gives the exact place. Where the line fades it is drawn on.
    Below each stick the atlas has a dark ragged streak and two dark wedges, which no real controller has: the shade beside them goes on through them."""
    o=Outline(m); at=np.array(SEAM,float); y,x=np.nonzero(body&((reg==1)|(reg==2))); p=pos[y,x]; flat=np.abs(nor[y,x,1]); s,d=o.at(p); P=o.length; light=det[y,x]
    # the walls unrolled along the outline, four pixels to a millimeter, and the dark line in them
    S=4; w=int(P*S)+1; k=(d<5)&(flat<0.86); r=np.round((p[:,1]+22)*S).astype(int); k&=(r>=0)&(r<54*S); I=np.zeros((54*S,w),np.float32); C=I.copy(); i=np.round(s*S).astype(int)%w; np.add.at(I,(r[k],i[k]),light[k]); np.add.at(C,(r[k],i[k]),1)
    blur=lambda a:cv2.GaussianBlur(a,(0,0),0.7); D=blur(I)/np.maximum(blur(C),1e-3); D[blur(C)<0.02]=0; fine=D-cv2.medianBlur(D.astype(np.uint8),15).astype(np.float32); t=(np.arange(w)+0.5)/S; mm=np.minimum(t,P-t); g=np.interp(mm,at[:,0],at[:,1]); line=g.copy()
    for c in range(w):
        a=int((g[c]+20.6)*S); q=fine[a:int((g[c]+23.4)*S)+1,c]
        if len(q) and q.min()<-7 and not 224.8<mm[c]<232 and not 136<mm[c]<150: line[c]=-22+(a+int(q.argmin())+0.5)/S
    e=line-g; e=cv2.medianBlur(np.r_[e[-20:],e,e[:20]].astype(np.float32)[None],5); line=g+cv2.GaussianBlur(e,(0,0),5)[0][20:-20]; back=lambda s:np.interp(s,t,line,period=P)
    h=back(s); wall=d<6; reg=reg.copy(); det=det.copy(); reg[y,x]=np.where(np.where(wall,p[:,1]<h,reg[y,x]==1),1,2)
    # the streaks and the wedges
    mm=np.minimum(s,P-s); streak=wall&(np.abs(mm-242.3)<3.2)&(p[:,1]>-19.5)&(p[:,1]<4.6)&(flat<0.5)&(light<118); wedge=wall&(mm>224.6)&(mm<231.5)&(p[:,1]>-19)&(p[:,1]<9)&(flat<0.5)&(light<112); beside=np.abs(p[:,1]-h)<0.3
    M=np.zeros(reg.shape,np.uint8); k=(streak|wedge)&~beside; M[y[k],x[k]]=1; M=cv2.dilate(M,np.ones((3,3),np.uint8)); two=np.zeros(reg.shape,bool); two[y,x]=True; M[~two]=0; M[y[beside],x[beside]]=0
    good=(two&(M==0)).astype(np.float32); even=cv2.GaussianBlur(det*good,(0,0),9)/np.maximum(cv2.GaussianBlur(good,(0,0),9),1e-3); det=np.where(M>0,np.clip(even,112,132),det)
    # the line goes on where the atlas lets it fade
    along=np.max([np.clip((mm-a)/2,0,1)*np.clip((b-mm)/2,0,1) for a,b in ((2,46),(67,107),(121,164))],0); v=along*np.exp(-((p[:,1]-h)/0.19)**2)*wall*(flat<0.6); dark=128*(1-0.6*v); k=(v>0.05)&(dark<det[y,x]-2); det[y[k],x[k]]=dark[k]
    # under the sticks the atlas has faint spots of its own light and a ragged line: there the wall becomes even, and the seam has one width
    by=np.clip((mm-221)/4,0,1)*np.clip((0.8-flat)/0.25,0,1)*wall; r=np.clip(np.round((p[:,1]+22)*S).astype(int),0,54*S-1); i=np.round(s*S).astype(int)%w; k=(by>0)&(np.abs(p[:,1]-h)>0.7)&(det[y,x]>112); I=np.zeros((54*S,w),np.float32); C=I.copy(); np.add.at(I,(r[k],i[k]),det[y[k],x[k]]); np.add.at(C,(r[k],i[k]),1)
    I,C=[cv2.GaussianBlur(a,(0,0),6*S) for a in (I,C)]; e=np.clip((I/np.maximum(C,1e-4))[r,i],122,132)*(1-0.6*np.exp(-((p[:,1]-h)/0.19)**2)); det[y,x]=det[y,x]*(1-by)+e*by
    # a stick's collar has its upper and its lower wall on the same texels: the lower one is seen
    y,x,low=twice(m,len(reg)); k=(np.hypot(np.abs(low[:,0])-23.1,low[:,2]+11.1)<20)&two[y,x]; y,x,low=y[k],x[k],low[k]; reg[y,x]=np.where(low[:,1]<back(o.at(low)[0]),1,2); near=np.abs(low[:,1]-back(o.at(low)[0]))<0.7; det[y,x]=np.clip(det[y,x],np.where(near,104,122),132)
    # in the crease between a collar and its handle the atlas is black
    y,x=np.nonzero(body&(reg==1)); p=pos[y,x]; k=(np.abs(np.abs(p[:,0])-39.2)<1.8)&(np.abs(p[:,1]+16.6)<3.4)&(np.abs(p[:,2]+13.8)<2.4); y,x=y[k],x[k]; det[y,x]=np.clip(det[y,x],124,132)
    return reg,det


def port(reg,det):
    """The walls of the recess around the USB port and the plate with the four lamps are plastic of the shell, in the shades of Sony's pictures of a white controller from behind.
    Only the port itself stays as the atlas has it. Places in texels, measured in the atlas."""
    x0,y0,x1,y1=1050,84,1346,200; q=8; W,H=(x1-x0)*q,(y1-y0)*q; P=lambda *p:np.round(np.array([[(x-x0)*q,(y-y0)*q] for x,y in p])).astype(np.int32); yy,xx=np.mgrid[0:H,0:W]/q; xx+=x0; yy+=y0
    def field(p,r): m=np.zeros((H,W),np.uint8); cv2.fillPoly(m,[P(*p)],1); return cv2.morphologyEx(m,cv2.MORPH_OPEN,cv2.getStructuringElement(cv2.MORPH_ELLIPSE,(2*int(r*q)+1,)*2)).astype(np.float32)
    l,t,r,b=1072,139.5,1144.5,176; recess=field(((1064,124.4),(1154.6,124.4),(1156.8,140),(1151.6,186.8),(1066.4,186.8),(1061.6,140)),4.5); hole=field(((l,t),(r,t),(r,b),(l,b)),3.5); tone=np.ones((H,W),np.float32); L,T,R,B=1056,118,1162,192
    for k,p in ((.955,((L,T),(R,T),(r,t),(l,t))),(.90,((L,T),(l,t),(l,b),(L,B))),(.975,((R,T),(r,t),(r,b),(R,B))),(1.07,((L,B),(l,b),(r,b),(R,B)))): cv2.fillPoly(tone,[P(*p)],k)
    s=1+(cv2.GaussianBlur(tone,(0,0),1.3*q)-1)*recess; f=cv2.GaussianBlur(field(((1191,88),(1333,88),(1333,133.5),(1191,133.5)),1),(0,0),1.2*q); plate=np.ones((H,W),np.float32)
    for k,a,c in ((.90,(1194.6,91.6),(1328.6,91.6)),(.94,(1194.4,91.6),(1192.3,136)),(.94,(1328.6,91.6),(1331.6,136))): cv2.line(plate,*[tuple(int(v) for v in e) for e in P(a,c)],k,int(1.1*q),cv2.LINE_AA)
    for c in (1205,1243.5,1281.4,1319.6): k=(np.abs(xx-c)<6.3)&(np.abs(yy-99.9)<5.8); plate[k]=(.13+.61*np.clip(.5-(xx-c)/15+(yy-99.7)/34,0,1))[k]
    down=lambda a:cv2.resize(a.astype(np.float32),(x1-x0,y1-y0),interpolation=cv2.INTER_AREA); d=det[y0:y1,x0:x1]; g=reg[y0:y1,x0:x1]; f=down(f); near=down(recess)>0
    d=d*(1-f)+128*f; d=np.where(near,128,d)*down(s)*np.where(f>0,down(plate),1); on=(g==1)|(g==2); det[y0:y1,x0:x1]=np.where(on,d,det[y0:y1,x0:x1]); g[on&(down(hole)>0.5)]=0
    return reg,det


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
    for x0,y0,x1,y1 in ((1060,124,1160,190),(496,1504,826,1726)): hold[y0:y1,x0:x1]=True      # the label on the rear stays as it is, the recess of the USB port is drawn in port()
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
    reg,det=seam(reg,det,mesh["MainBody"],body,pos,nor); reg,det=port(reg,det); hold[:200]=False; reg[hold]=0; reg2,idx,k=widen(reg,cov); det=np.where(k,det[idx[0],idx[1]],128); det=np.where(reg2==0,128,det); reg2,det=hidden.through("DS3",reg2,det)
    Image.fromarray(reg2).save(OUT+"/Regions.png",optimize=True); Image.fromarray(np.clip(det+.5,0,255).astype(np.uint8)).save(OUT+"/Detail.jpg",quality=94,optimize=True)
    print({NAMES[r]:int((reg==r).sum()) for r in np.unique(reg)})
