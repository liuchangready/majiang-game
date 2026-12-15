// 两个设计页共用。局部 u 向玩家右手，v 指向玩家，原点在最右一组的外角。
// 先在桌面内摆牌，沿相机高度绘制露出的边。近远两端共用一个消失点。
const MeldPreview=(()=>{
 const anchors=[[1015,566],[32,519],[228,18],[882,10]];
 const basis=[[1,0],[0,1],[-1,0],[0,-1]];
 const thickness=()=>TileSkin.meldDepth(6.5);
 function projector(seat){
  const [x,y]=anchors[seat],[a,b]=basis[seat];
  const horizon=1170,scale=.8*(1+y/1800),depth=.642*(horizon+y)/1200;
  return (u,v,z=0)=>{
   const dx=(a*u-b*v)*scale,dy=(b*u+a*v)*scale*depth;
   const k=1/(1-dy/(horizon+y)),drop=z*k*scale;
   const px=540+(x-540+dx)*k;
   return [px+(540-px)*drop/1850,y+dy*k+drop];
  };
 }
 const point=p=>p.map(n=>n.toFixed(3)).join(',');
 const pts=points=>points.map(point).join(' ');
 const poly=(points,fill,stroke,w)=>'<polygon points="'+pts(points)+'" fill="'+fill+'" stroke="'+stroke+'" stroke-width="'+w+'" stroke-linejoin="round"/>';
 const line=(points,c,w,attr='')=>'<polyline points="'+pts(points)+'" fill="none" stroke="'+c+'" stroke-width="'+w+'" '+attr+'/>';
 function measure({values,called=-1,added=false},gap=0){
  const columns=values.map((value,i)=>{
   const side=i===called,w=side?44:34,h=side?34:44;
   return {value,side,w,h,extra:side&&added,depth:side&&added?2*h+gap:h};
  });
  const width=columns.reduce((sum,c)=>sum+c.w+gap,0)-gap;
  return {columns,width,height:Math.max(...columns.map(c=>c.depth))};
 }
 // 字形使用牌面中心的两个局部切向，横牌的长短轴与字形同时换向。
 function mark(P,u,v,side,value){
  const x=side?0:17,y=side?-17:0;
  const c=P(u,v),a=P(u+x,v+y),b=P(u-x,v-y),d=P(u-y*22/17,v+x*22/17),e=P(u+y*22/17,v-x*22/17);
  const m=[(a[0]-b[0])/18,(a[1]-b[1])/18,(d[0]-e[0])/26,(d[1]-e[1])/26,...c];
  return '<g transform="matrix('+m.join(' ')+')">'+(value==null?TileSkin.reverse():TileSkin.glyph(value))+'</g>';
 }
 function draw(seat,groups,explain=false){
  const P=projector(seat),edge=TileSkin.get('edge'),gap=explain?2:0;
  const parts=[],bounds=[],height=thickness();
  let right=0;
  for(const spec of groups){
   const {columns,width}=measure(spec,gap);
   const start=right-width;
   let u=start,top='',sides='',seams='',symbols='',outline=[];
   function panel(c,far,near,added){
    const face=[P(u,far),P(u+c.w,far),P(u+c.w,near),P(u,near)];
    const fill=TileSkin.get(c.value==null?'back':'face').paper;
    const accent=explain&&c.side?(added?'#77dcca':'#f2bc5e'):null;
    top+=poly(face,fill,edge.seam,.75);
    if(accent)seams+=poly(face,'none',accent,1.9);
    symbols+=mark(P,u+c.w/2,(near+far)/2,c.side,c.value);
   }
   for(const c of columns){
    outline.push([u,-c.depth],[u+c.w,-c.depth]);
    panel(c,-c.h,0,false);
    if(c.extra)panel(c,-c.depth,-c.h-gap,true);
    u+=c.w+gap;
   }
   // 沿玩家一侧保留列的分界点，让接缝从牌面延续到露出的厚度面。
   outline.push([right,0]);
   for(let i=columns.length-1;i>=0;i--){
    u-=columns[i].w+gap;
    outline.push([u,0]);
   }
   const face=outline.map(([x,y])=>P(x,y)),base=outline.map(([x,y])=>P(x,y,height));
   bounds.push(...face,...base);
   // 仅沿连续外轮廓挤出朝向镜头的段。横竖交界只在外露的台阶处补边。
   for(let i=0;i<face.length;i++){
    const j=(i+1)%face.length,a=face[i],b=face[j],d=base[i];
    if((b[0]-a[0])*(d[1]-a[1])-(b[1]-a[1])*(d[0]-a[0])>=0)continue;
    sides+=poly([a,b,base[j],d],edge.body,edge.line,.7)+TileSkin.edgeBand(a,b,base[j],d);
   }
   const shadow=poly(base.map(([x,y])=>[x,y+2]),'#0a182c55','none',0);
   const offset=seat===0?height+6:11;
   const guide=explain?line([P(start-7,offset),P(right+7,offset)],'#8ac2bd',1.25,'stroke-dasharray="4 3"'):'';
   parts.push({y:Math.max(...base.map(p=>p[1])),svg:'<g class="pile">'+shadow+sides+poly(face,edge.seam,edge.line,1)+top+seams+symbols+guide+'</g>'});
   // 侧家按最大露边预留组距，拖动厚度时下一组的牌面不会移动。
   right=start-(seat%2?27:10);
  }
  return {svg:parts.sort((a,b)=>a.y-b.y).map(p=>p.svg).join(''),bounds};
 }
 function detail(seat,spec){
  const {svg,bounds}=draw(seat,[spec],true);
  // 碰和加杠用同一个取景框，追加一张时不重新居中或缩放。
  if(spec.values.length===3&&spec.called>=0){
   const P=projector(seat),{width}=measure(spec,2);
   for(const x of [-width,0])for(const y of [-70,0])bounds.push(P(x,y),P(x,y,thickness()));
  }
  const xs=bounds.map(p=>p[0]),ys=bounds.map(p=>p[1]);
  const x=Math.min(...xs),y=Math.min(...ys),w=Math.max(...xs)-x,h=Math.max(...ys)-y;
  const scale=Math.min(3.3,450/(w+16),261/(h+16));
  return '<g transform="translate(260 155) scale('+scale+') translate('+(-x-w/2)+' '+(-y-h/2)+')">'+svg+'</g>';
 }
 return {draw,measure,detail};
})();
