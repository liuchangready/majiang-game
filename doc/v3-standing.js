// 本家和对家的立姿。每段只生成一个顶面、一个朝向镜头的表面和一组接缝。
// 对家仅传张数，无对应暗牌身份。选牌把本家同一排临时拆成两段。
const StandingPreview=(()=>{
 const defs=`<defs>
  <linearGradient id="standing-light" x2="0" y2="1">
   <stop stop-color="#fff" stop-opacity=".3"/><stop offset=".12" stop-color="#fff" stop-opacity=".06"/>
   <stop offset=".62" stop-color="#182237" stop-opacity=".01"/><stop offset=".96" stop-color="#192235" stop-opacity=".09"/>
   <stop offset="1" stop-color="#181e2e" stop-opacity=".27"/>
  </linearGradient>
 </defs>`;
 const path=(d,color,width,opacity=1)=>'<path d="'+d+'" fill="none" stroke="'+color+'" stroke-width="'+width+'" opacity="'+opacity+'" stroke-linejoin="round"/>';
 const rect=(x,y,w,h,r,c)=>'<rect x="'+x+'" y="'+y+'" width="'+w+'" height="'+h+'" rx="'+r+'" fill="'+c+'"/>';
 function strip(x,y,n,w,h,cap,values){
  if(!n)return '';
  const back=!values,skin=TileSkin.get(back?'back':'face'),edge=TileSkin.get('edge');
  const span=w*n,bevel=w*.041,front=h-cap;
  // 顶面的远边向画面中线收拢。两侧的接缝沿同一条投影线延伸到正面。
  const rear=u=>u+(540-x-u)*cap/1450;
  const outer='M0 '+cap+' L'+rear(0)+' 0 H'+rear(span)+' L'+span+' '+cap+'Z';
  const rim=back?'color-mix(in srgb,'+edge.body+' 20%,white)':TileSkin.get('back').paper;
  let t=rect(.6,3,span,h+1,bevel*1.5,'#08152377')+
    '<path d="'+outer+'" fill="'+rim+'" stroke="'+edge.line+'" stroke-width=".9"/>'+
    path('M'+rear(0)+' .7H'+rear(span),'white',1,.64)+
    path('M0 '+(cap-1)+'H'+span,back?edge.body:edge.line,1.6,.83)+
    rect(0,cap-.5,span,front+.5,bevel,skin.paper)+
    rect(0,cap-.5,span,front+.5,bevel,'url(#standing-light)')+
    path('M0 '+cap+'V'+(h-bevel)+'Q0 '+h+' '+bevel+' '+h+'H'+(span-bevel)+'Q'+span+' '+h+' '+span+' '+(h-bevel)+'V'+cap,edge.line,1.1);
  let seams='',light='',symbols='';
  for(let i=0;i<n;i++){
   const u=w*i;
   if(i)seams+='M'+rear(u)+' 0L'+u+' '+cap+'V'+h;
   light+='M'+(u+bevel*.67)+' '+(h-bevel*1.8)+'V'+(cap+bevel*1.3)+'Q'+(u+bevel*.67)+' '+(cap+bevel*.5)+' '+(u+bevel*1.6)+' '+(cap+bevel*.5)+'H'+(u+w-bevel*1.35);
   const size=back ? .86 : .96;
   symbols+='<g transform="translate('+(u+w/2)+' '+(cap+front/2)+') scale('+w*size/18+' '+front*size/26+')" opacity="'+(back ? .24 : 1)+'">'+
    (back?TileSkin.reverse():TileSkin.glyph(values[i]))+'</g>';
  }
  t+=path(light,'white',back?1:1.6,.53)+path(seams,edge.line,back?1.2:1.65,.9)+symbols;
  return '<g class="standing" transform="translate('+x+' '+y+')">'+t+'</g>';
 }
 return {defs,own:(values,x,y,w,h,cap)=>strip(x,y,values.length,w,h,cap,values),
  opposite:(count,x,y,w)=>strip(x,y,count,w,36,6.5,null)};
})();
