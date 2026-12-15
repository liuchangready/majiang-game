// 四家手牌和牌河设计稿共用同一套透视及立直标记。
const RiverPreview = (() => {
const matrix=[[1,0,0,1],[0,1,-1,0],[-1,0,0,-1],[0,-1,1,0]];
function project(s,u,v,z=0){
 const [a,b,c,d]=matrix[s],x=a*u+c*v,y=b*u+d*v,k=1/(1-.00115*y);
 return [x*k,(y*.77-z)*k]
}
const xy=p=>p.map(m=>m.toFixed(3)).join(',');
const poly=(points,fill,attr='')=>'<polygon points="'+points.map(xy).join(' ')+'" fill="'+fill+'" '+attr+'/>';
const path=(points,stroke,w)=>'<polyline points="'+points.map(xy).join(' ')+'" stroke="'+stroke+'" stroke-width="'+w+'" fill="none" stroke-linejoin="round"/>';
function label(x,y,value,size,color,attr=''){return '<text x="'+x+'" y="'+y+'" text-anchor="middle" font-family="Microsoft YaHei,sans-serif" font-size="'+size+'" fill="'+color+'" '+attr+'>'+value+'</text>'}
function center(active){
 let t='<rect x="-56" y="-32" width="112" height="64" rx="5" fill="#0c182b" stroke="#74849c" stroke-width="1.4"/><rect x="-29" y="-15" width="58" height="30" rx="3" fill="#1c3349"/>';
 t+=label(0,-2,'东一局',9,'#f1d59e')+label(0,10,'余 45',7,'#a7e3df');
 for(let s=0;s<4;s++){
 t+='<g transform="rotate('+(90*s)+')">'+label(0,s%2?43:23,active[s]?'24000':'25000',7,'#e0e7f2');
 if(active[s]){const y=s%2?50:28;t+='<rect x="-18" y="'+(y-2.1)+'" width="36" height="4.2" rx="1.5" fill="#fff9ed"/><circle cx="0" cy="'+y+'" r="1.55" fill="#c83839"/>'}
 t+='</g>'}
 return t;
}
function row(s,r,count,mark,skipped,values){
 // 对家近侧的厚度朝记分盘落下，按滑杆最大值给立直棒留空。
 const v0=(s%2?64:s===2?52:46)+r*27.7,v1=v0+26;
 const P=(u,v,z)=>project(s,u,v,z);
 const top=[],bottom=[],joins=[],glyph=[];
 const edge=TileSkin.get('edge');
 let x=-54;
 for(let j=0;j<count;j++){
  const index=r*6+j+1,side=index===mark,w=side?26:18,inner=side?v0+8:v0;
  const a=P(x,inner),b=P(x+w,inner),c=P(x+w,v1),d=P(x,v1);
  top.push(a,b);bottom.push(d,c);if(j>0)joins.push(path([P(x,Math.max(inner,index-1===mark?v0+8:v0)),d],edge.seam,.72));
  const mid=P(x+w/2,(inner+v1)/2);
  const right=side?P(x+w/2,(inner+v1)/2-1):P(x+w/2+1,(inner+v1)/2);
  const down=side?P(x+w/2+1,(inner+v1)/2):P(x+w/2,(inner+v1)/2+1);
  const M=[right[0]-mid[0],right[1]-mid[1],down[0]-mid[0],down[1]-mid[1],...mid];
  const f=(index-1+(skipped&&index>=mark?1:0)+s*5)%18;
  const value=values?values[j]:['北','九','南',4,'發',6,'中',3,'西','中',8,'發',5,'東','五','西',1,'南'][f];
  glyph.push('<g transform="matrix('+M.join(' ')+')">'+TileSkin.glyph(value)+'</g>');x+=w;
 }
 const outline=top.concat(bottom.reverse());let body='';
 const drop=p=>[p[0],p[1]+TileSkin.riverDepth(2.6)*(1+.00115*p[1]/.77)];
 for(let i=0;i<outline.length;i++){
  const a=outline[i],b=outline[(i+1)%outline.length];
  if(b[0]>=a[0])continue;
  const c=drop(b),d=drop(a);
  body+=poly([a,b,c,d],edge.body,'stroke="'+edge.line+'" stroke-width=".35"')+TileSkin.edgeBand(a,b,c,d);
 }
 return body+poly(outline,TileSkin.get('face').paper,'stroke="'+edge.line+'" stroke-width=".75" stroke-linejoin="round"')+joins.join('')+glyph.join('');
}
return {center,row};
})();
