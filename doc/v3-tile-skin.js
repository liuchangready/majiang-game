// 设计稿共用的三项外观。牌种、可见性、位置与转向由布局传入。
const TileSkin = (() => {
  const catalog = {
    face: [
      {name:'象牙白', paper:'#fffdf6', ink:'#21354d', red:'#ab302d', green:'#11694e', font:'KaiTi, serif'},
      {name:'青瓷', paper:'#d4eee9', ink:'#153766', red:'#b03728', green:'#006354', font:'Microsoft YaHei, sans-serif'},
      {name:'墨金', paper:'#213242', ink:'#fff2c9', red:'#ff9980', green:'#78e3c8', font:'Microsoft YaHei, sans-serif'}
    ],
    edge: [
      {name:'暖灰', body:'#baaa91', line:'#695d4e', seam:'#958674'},
      {name:'竹青', body:'#5ca88e', line:'#183f3b', seam:'#387666'},
      {name:'黄铜', body:'#dca34f', line:'#70431c', seam:'#ad7432'}
    ],
    back: [
      {name:'琥珀', paper:'#e49a32', detail:'#ffe1a2', motif:'diamond'},
      {name:'松绿', paper:'#126455', detail:'#9be2bf', motif:'ring'},
      {name:'靛蓝', paper:'#283e81', detail:'#b9cbff', motif:'star'}
    ]
  };
  const params = new URLSearchParams(location.search);
  // 平放厚度是几何参数，与三项换肤资源无关。100% 对应初版的露边高度。
  const defaults={meldDepth:230,riverDepth:200};
  const maxDepth={meldDepth:230,riverDepth:220};
  const depths={...defaults};
  for(const key of Object.keys(depths)){
    const requested=Number(params.get(key)??params.get('depth'));
    if(requested>=100&&requested<=maxDepth[key])depths[key]=Math.round(requested/5)*5;
  }
  const meldDepth=base=>base*depths.meldDepth/100;
  const riverDepth=base=>base*depths.riverDepth/100;
  function edgeBand(a,b,c,d){
    const at=(p,q,t)=>p.map((v,i)=>v+(q[i]-v)*t);
    const strip=(from,to,fill,opacity)=>{
      const points=[at(a,d,from),at(b,c,from),at(b,c,to),at(a,d,to)];
      return '<polygon points="'+points.map(p=>p.join(',')).join(' ')+'" fill="'+fill+'" opacity="'+opacity+'"/>';
    };
    return strip(0,.24,'white',.32)+strip(.74,1,get('edge').line,.44);
  }
  const selected = {};
  for (const key of Object.keys(catalog)) {
    const i = Number(params.get(key));
    selected[key] = Number.isInteger(i) && catalog[key][i] ? i : 0;
  }
  const get = key => catalog[key][selected[key]];
  function text(value,y,size,fill) {
    return '<text text-anchor="middle" y="'+y+'" font-family="'+get('face').font+'" font-size="'+size+'" font-weight="bold" fill="'+fill+'">'+value+'</text>';
  }
  // 以正立的 18 × 26 牌面为基准。横牌和侧家由外层变换处理。
  function glyph(value) {
    const f = get('face');
    if (typeof value === 'string' && /^s[235678]r?$/.test(value)) {
      const count = Number(value[1]);
      const rows = {2:[1,1],3:[1,2],5:[2,1,2],6:[3,3],7:[1,3,3],8:[2,4,2]}[count];
      return rows.map((cols,r) => Array.from({length:cols},(_,c) => {
        const x=(c-(cols-1)/2)*Math.min(6,15/cols);
        const y=(r-(rows.length-1)/2)*22/rows.length;
        const h=20/rows.length-1.3;
        const color=value.endsWith('r') || (count===7 && r===0) ? f.red:f.green;
        return '<g transform="translate('+x+' '+y+')" stroke="'+color+'" stroke-linecap="round">'+
          '<path d="M0 '+(-h/2)+'v'+h+'" stroke-width="1.8"/>'+
          '<path d="M-1.25 '+(-h/2)+'h2.5 M-1.25 0h2.5 M-1.25 '+(h/2)+'h2.5" stroke-width="1.1"/></g>';
      }).join('')).join('');
    }
    if (typeof value === 'number') {
      const points = {
        1:[[0,0]], 2:[[0,-5],[0,5]], 3:[[-4,-6],[0,0],[4,6]], 4:[[-4,-5],[4,-5],[-4,5],[4,5]],
        5:[[-4,-6],[4,-6],[0,0],[-4,6],[4,6]],
        6:[-6,0,6].flatMap(y=>[[-3.4,y],[3.4,y]]),
        8:[-8,-2.7,2.7,8].flatMap(y=>[[-3.4,y],[3.4,y]])
      };
      return points[value].map(([x,y],i)=>'<circle cx="'+x+'" cy="'+y+'" r="'+(value===1?5:2)+'" fill="none" stroke="'+[f.red,f.green,f.ink][i%3]+'" stroke-width="1.3"/>').join('');
    }
    if (value==='白') return '<rect x="-6" y="-9" width="12" height="18" rx="1" fill="none" stroke="'+f.ink+'" stroke-width="1.4"/>';
    if ('一四五六八九'.includes(value)) return text(value,-1,10.5,f.ink)+text('萬',9,10.5,f.red);
    return text(value,5,14,value==='發'?f.green:value==='中'?f.red:f.ink);
  }
  function reverse(compact=false) {
    const back=get('back');
    const motif = {diamond:'<path d="M0 -5L4 0 0 5 -4 0Z"/>',
      ring:'<circle r="4"/><circle r="2"/>',
      star:'<path d="M0 -6L1 -1 5 0 1 1 0 6 -1 1 -5 0 -1 -1Z"/>'};
    const frame=compact?'':'<rect x="-7" y="-11" width="14" height="22" rx="1.3"/>';
    return '<g fill="none" stroke="'+back.detail+'" stroke-width="'+(compact?1.1:.72)+'">'+frame+motif[back.motif]+'</g>';
  }
  function panel(value) {
    const hidden = value===null;
    return '<rect x="-9" y="-13" width="18" height="26" rx=".85" fill="'+get(hidden?'back':'face').paper+'"/>'+(hidden?reverse():glyph(value));
  }
  function samples() {
    const e = get('edge');
    const values=['五',5,'發',null,null,null,null,'中','中',null];
    return values.map((v,i)=>{
      const x=11+18*i+(i>=3?9:0)+(i>=6?9:0);
      return '<g transform="translate('+x+' 15)"><path d="M-9 12H9V17H-9Z" fill="'+e.body+'" stroke="'+e.line+'" stroke-width=".45"/>'+panel(v)+'<rect x="-9" y="-13" width="18" height="26" rx=".85" stroke="'+e.seam+'" stroke-width=".5" fill="none"/></g>';
    }).join('');
  }
  function mount(redraw) {
    const root=document.getElementById('skin');
    root.innerHTML='<div><b>全桌用牌</b><div class="samples"><svg viewBox="0 0 202 35" aria-label="手牌、暗牌和暗杠示例"></svg></div></div><div class="pickers"></div><button type="button">恢复默认</button>';
    const labels={face:'牌面',edge:'牌边',back:'牌背'};
    const controls=root.querySelector('.pickers');
    for (const [k,choices] of Object.entries(catalog)) {
      const label=document.createElement('label');
      label.textContent=labels[k];
      const input=document.createElement('select');
      input.name=k;
      choices.forEach(item=>input.add(new Option(item.name)));
      input.onchange=()=>{selected[k]=input.selectedIndex;refresh()};
      label.append(input);
      controls.append(label);
    }
    const sliders=document.createElement('div');
    sliders.className='depths';
    for(const [key,name] of Object.entries({meldDepth:'副露厚度',riverDepth:'牌河厚度'})){
      const label=document.createElement('label');
      label.innerHTML=name+'<input type="range" name="'+key+'" min="100" max="'+maxDepth[key]+'" step="5" aria-label="'+name+'，100% 为初版"><span></span>';
      const input=label.querySelector('input');
      input.oninput=()=>{depths[key]=Number(input.value);refresh()};
      sliders.append(label);
    }
    controls.append(sliders);
    function refresh(){
      const query = new URLSearchParams({...selected,...depths});
      sliders.querySelectorAll('input').forEach(input=>{
        input.value=depths[input.name];
        input.nextElementSibling.textContent=input.value+'%';
        input.setAttribute('aria-valuetext',input.value+'%');
      });
      for(const link of document.querySelectorAll('a[href^="V3_"]'))
        link.href=link.getAttribute('href').split('?')[0]+'?'+query;
      controls.querySelectorAll('select').forEach(input=>input.selectedIndex=selected[input.name]);
      root.querySelector('svg').innerHTML=samples();
      redraw();
    }
    root.querySelector('button').onclick=()=>{
      Object.assign(depths,defaults);
      Object.keys(selected).forEach(k=>selected[k]=0);
      refresh();
    };
    refresh();
  }
  return {get,glyph,reverse,panel,mount,meldDepth,riverDepth,edgeBand};
})();
