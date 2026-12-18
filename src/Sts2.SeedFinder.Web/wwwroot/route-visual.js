
// A chests-in-a-row witness, or null. Its matches are the streak's rooms in order, marked with
// the placeholder item "treasure" rather than a real relic.
function routeStreak(witness) {
  const chests=(witness?.matches ?? []).filter(match=>match.kind==='chest' && match.item==='treasure');
  if(!chests.length) return null;
  return {act:chests[0].act,from:chests[0].row,to:chests.at(-1).row,
    keys:chests.map(match=>`${match.act}:${match.row}:${match.column}`)};
}
// Annotate only choices already supplied by the predictor. Unknown instruction formats stay
// in the general conditions; never guess a room or a player's available balance.
function routeActionPlan(witness) {
  const route=witness.route ?? [], at=new Map(), beforeActs=new Map(), general=[];
  const key=point=>`${point.act}:${point.row}:${point.column}`;
  const push=(map,id,text)=>{const list=map.get(id) ?? []; if(!list.includes(text)) list.push(text); map.set(id,list);};
  const place=(point,text)=> {
    if(route.some(step=>key(step)===key(point))) push(at,key(point),text);
    else if(point.row===0) push(beforeActs,point.act,text);
    else general.push(`Act ${point.act}, row ${point.row}, column ${point.column}: ${text}`);
  };
  const matches=[...new Map((witness.matches ?? []).map(match=>[
    `${key(match)}:${match.slot}:${match.kind}:${match.item}:${match.source}`,match])).values()];
  for(const match of matches) {
    let instruction=match.instruction.replace(/^Act \d+, row \d+, column \d+:\s*/,'');
    let condition=match.condition ?? '';
    if(match.source==='Shop') {
      instruction=instruction.replace(/^at shop visit \d+,\s*/,'')
        .replace(/^(P\d+) can buy (.+) from relic slot (\d+) for (\d+) gold\.$/,'$1: buy $2 (slot $3, $4 gold).')
        .replace(/^(P\d+) can buy (.+) for (\d+) gold\.$/,'$1: buy $2 ($3 gold).');
      // This exact standard caveat is repeated by the budget annotation below.
      condition=condition.replace(/^The offer is predicted; reaching the required gold balance is not simulated\.\s*/,'');
      condition=condition.replace(/^Gold budget checked assuming all combat gold is collected and only required purchases are made\.\s*/,'');
    }
    place(match,instruction+(condition ? ` Condition: ${condition}` : ''));
  }
  const baskets=new Map();
  for(const match of matches.filter(match=>match.source==='Shop')) {
    const id=`${key(match)}:${match.slot}`, basket=baskets.get(id) ?? {point:match,slot:match.slot,total:0,unknown:false};
    if(Number.isFinite(match.goldCost) && match.goldCost>=0) basket.total+=match.goldCost;
    else basket.unknown=true;
    baskets.set(id,basket);
  }
  for(const basket of baskets.values()) {
    const checked=(witness.goldBudget ?? []).find(check=>check.act===basket.point.act && check.row===basket.point.row
      && check.column===basket.point.column && check.slot===basket.slot && check.requiredGold===basket.total
      && !basket.unknown && check.goldBefore>=check.requiredGold && check.goldAfter===check.goldBefore-check.requiredGold);
    place(basket.point,checked
      ? `P${basket.slot+1}: budget checked. Arrive with ${checked.goldBefore} gold; spend ${checked.requiredGold}; leave with ${checked.goldAfter}. Collect all gold and make no extra purchases.`
      : basket.unknown && !basket.total ? `P${basket.slot+1}: purchase budget unknown. Affordability not verified.`
        : `P${basket.slot+1}: need at least ${basket.total} gold on arrival${basket.unknown ? ' plus unpriced purchases' : ''}. Affordability not verified.`);
  }
  for(const instruction of witness.instructions ?? []) {
    const ancient=instruction.match(/^At Act (\d+)'s /);
    const located=instruction.match(/^Act (\d+), row (\d+), column (\d+):\s*/);
    if(ancient) {
      const act=Number(ancient[1]), step=route.find(step=>step.act===act && step.room==='Ancient');
      if(step) place(step,instruction); else push(beforeActs,act,instruction);
    } else if(located) place({act:Number(located[1]),row:Number(located[2]),column:Number(located[3])},instruction.slice(located[0].length));
    else if(/^P\d+: (?:take .+ from Neow|at Neow,)/.test(instruction)) push(beforeActs,1,instruction);
    else general.push(instruction);
  }
  for(const rule of witness.relicRules ?? []) {
    const name=String(rule.item).split('_').map(word=>word.charAt(0).toUpperCase()+word.slice(1)).join(' ');
    if(rule.disposition==='Optional')place(rule,`P${rule.slot+1}: optional elite relic — take or skip ${name}. ${rule.reason}`);
    if(rule.disposition==='Take')place(rule,`P${rule.slot+1}: take ${name} from this ${rule.source==='Elite combat'?'elite reward':'chest'}. ${rule.reason}${rule.item==='old_coin'?' Grants 300 gold here; included in later checked budgets.':''}`);
    if(rule.disposition==='Skip' && rule.slot<0)place(rule,`Leave ${name} unclaimed. ${rule.reason}`);
  }
  // Repeat the current route policy at every room. A blank room must not look like
  // permission to spend freely or acquire unmodelled relic effects.
  // Whether a ? becomes a chest depends only on how many ? rooms came before it, so a streak
  // route puts no conditions on gold, cards or relics. The exception is the part of a route that
  // has to reach Juzu Bracelet, where the rules are what makes the bracelet turn up.
  const braceletAt=routeStreak(witness)
    ? Math.max(-1,...matches.filter(match=>match.kind==='relic').map(match=>route.findIndex(step=>key(step)===key(match))))
    : route.length;
  for(const [index,step] of route.entries()) {
    if(index>braceletAt) break;
    const local=matches.filter(match=>key(match)===key(step));
    const checkedDeck=(witness.deckChecks ?? []).some(check=>check.checked);
    const cardRule=local.some(match=>match.kind==='card')
      ? 'Take the card reward(s) named above for the indicated players.'+(checkedDeck?' All other players skip their card rewards.':'')
      : 'No specific card pick is required here.'+(checkedDeck?' Skip card rewards to preserve the checked deck.':'');
    const extraCards=checkedDeck?' Skip unlisted cards to preserve the checked deck.':' Other card choices are unverified.';
    let note;
    switch(step.room) {
      case 'Shop':
        note=local.some(match=>match.source==='Shop')
          ? 'Buy only the listed items. No other purchases, card removals or restocking.'
          : 'Enter, but buy nothing. No card removals or restocking.';
        break;
      case 'Monster':
        note=`Defeat all enemies before escape; collect all gold. ${cardRule}${extraCards}`;
        break;
      case 'Elite':
        {
          const optional=(witness.relicRules ?? []).some(rule=>key(rule)===key(step) && rule.disposition==='Optional');
          const mustTake=local.some(match=>match.kind==='relic') || (witness.relicRules ?? []).some(rule=>key(rule)===key(step) && rule.disposition==='Take');
          note=`Defeat all enemies; collect all gold. ${cardRule} ${mustTake ? 'Take the relic(s) required above.' : 'No relic acquisition is required here.'} ${optional?'Take or skip the explicitly optional relics; skip all other relics.':'Skip all unlisted relic rewards.'}${extraCards}`;
        }
        break;
      case 'Boss':
        note=step.act===3
          ? 'Defeat the boss. No ordinary gold/card reward is modeled here.'
          : `Win; collect all gold. ${cardRule} Skip unlisted relics.${extraCards}`;
        break;
      case 'Treasure':
        note=local.some(match=>match.source==='Chest') || (witness.relicRules ?? []).some(rule=>key(rule)===key(step) && rule.disposition==='Take')
          ? 'Only the indicated players claim relics; everyone else explicitly skips. Leave other relics unclaimed.'
          : 'Everyone explicitly skips; leave all relics unclaimed.';
        break;
      case 'RestSite':
        note='Rest only; do not upgrade or use other rest-site actions.';
        break;
      case 'Ancient':
        note=at.has(key(step))
          ? 'Take the listed options and preserve the stated deck conditions. Other options are not verified.'
          : 'Required Ancient choices were not supplied. No option is certified safe.';
        break;
      default:
        note='Room choices, costs and conditions are not modeled; no action is certified safe.';
    }
    place(step,'Room rules: '+note);
  }
  return {at,beforeActs,general:[...new Set(general)]};
}

// Standalone SVG: coordinates come from the witness, never inferred alternative paths.
function routeDiagramSvg(witness, seed = '') {
  const escape = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&apos;'}[c]));
  const route = witness.route ?? [];
  const acts = [...new Set(route.map(step => step.act))];
  const plan=routeActionPlan(witness);
  const panel = 450, width = Math.max(700, acts.length * panel + 32);
  const wrap = (text,limit=Math.floor((width-64)/7.2)) => {
    const lines = []; let line = '';
    for (const word of String(text).split(/\s+/)) {
      if (line && (line + ' ' + word).length > limit) { lines.push(line); line = ''; }
      line += (line ? ' ' : '') + word;
    }
    if (line) lines.push(line);
    return lines;
  };
  const layouts=acts.map(act=>{
    const before=(plan.beforeActs.get(act) ?? []).flatMap(text=>wrap(text,59));
    const steps=route.filter(step=>step.act===act).map(step=>{
      const notes=(plan.at.get(`${step.act}:${step.row}:${step.column}`) ?? []).flatMap(text=>wrap(text,29));
      return {step,notes,height:Math.max(34,25+notes.length*14),y:0};
    });
    return {act,before,steps,height:steps.reduce((sum,entry)=>sum+entry.height,0)};
  });
  const routeBottom=147+Math.max(0,...layouts.map(layout=>layout.height));
  for(const layout of layouts) {
    let cursor=routeBottom-layout.height;
    for(const entry of [...layout.steps].reverse()) {entry.y=cursor;cursor+=entry.height;}
  }
  const chartBottom=routeBottom+65+Math.max(0,...layouts.map(layout=>layout.before.length))*15;
  const displayedActs=new Set(acts);
  const notes=[...plan.general,...[...plan.beforeActs].filter(([act])=>!displayedActs.has(act)).flatMap(([act,texts])=>texts.map(text=>`Before Act ${act}: ${text}`))];
  const noteLines = notes.flatMap((note, index) => wrap(`${index + 1}. ${note}`));
  const height = chartBottom + 65 + noteLines.length * 19;
  const out = [`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${width} ${height}" width="${width}" height="${height}" role="img" aria-labelledby="routeTitle routeDescription">`,
    `<title id="routeTitle">${escape(seed ? 'Seed ' + seed + ': ' : '')}Required route</title>`,
    '<desc id="routeDescription">Start at the bottom of each act and climb upward, then move to the next act. Choices and purchase budgets are beside their rooms. Checked balances depend on the stated gold-collection and spending policy; older unverified budgets are labelled. Columns count from the left starting at one.</desc>',
    '<rect width="100%" height="100%" fill="#18191f"/>',
    '<g font-family="Segoe UI,Arial,sans-serif" fill="#eeeaf1">',
    `<text x="22" y="28" font-size="19" font-weight="700">${escape(seed ? 'Seed ' + seed + ' · ' : '')}Required route</text>`,
    '<text x="22" y="51" font-size="12" fill="#c1bbc9">Start at the bottom and climb ↑ each act, then move right. Gold = required path · amber = matched reward.</text>'];
  const symbols = {Monster:'M',Elite:'E',Treasure:'T',RestSite:'R',Shop:'S',Boss:'B',Ancient:'A',Unknown:'?'};
  layouts.forEach(({act,before,steps}, index) => {
    const left = 16 + index * panel;
    const x = step => left + 38 + (step.column - 1) * 25;
    out.push(`<rect x="${left}" y="67" width="${panel - 12}" height="${chartBottom - 67}" rx="10" fill="#22232c" stroke="#494550"/>`,
      `<text x="${left + 15}" y="88" font-size="15" font-weight="700">Act ${escape(act)} · climb upward ↑</text>`);
    if(before.length) {
      out.push(`<text x="${left+15}" y="${routeBottom+40}" fill="#ffcc77" font-size="12" font-weight="700">Before entering this act</text>`);
      before.forEach((line,i)=>out.push(`<text x="${left+15}" y="${routeBottom+57+i*15}" font-size="11" fill="#ffcc77">${escape(line)}</text>`));
    }
    for (let col = 1; col <= 7; col++) out.push(`<text x="${left + 38 + (col - 1) * 25}" y="${steps.at(-1).y-19}" text-anchor="middle" fill="#a6a0ae" font-size="10">${col}</text>`);
    steps.slice(1).forEach(({step,y},i) => out.push(`<line data-route-edge="${act}" x1="${x(steps[i].step)}" y1="${steps[i].y}" x2="${x(step)}" y2="${y}" stroke="#e5bc59" stroke-width="3"/>`));
    steps.forEach(({step,y,notes}) => {
      const matches = (witness.matches ?? []).filter(match => match.act === step.act && match.row === step.row && match.column === step.column);
      const title = `Act ${step.act}, row ${step.row}, column ${step.column}: ${step.fromUnknown?'? → ':''}${step.room}`;
      out.push(`<g data-route-step="${step.act}:${step.row}:${step.column}"><title>${escape(title + matches.map(match => '\n' + match.instruction + (match.condition ? ' — ' + match.condition : '')).join(''))}</title>`,
        `<text x="${left+8}" y="${y+4}" font-size="10" fill="#bdb6c7">r${step.row}</text>`,
        `<circle cx="${x(step)}" cy="${y}" r="11" fill="${matches.length ? '#e5bc59' : '#373545'}" stroke="#e5bc59" stroke-width="2"/>`,
        `<text x="${x(step)}" y="${y+4}" text-anchor="middle" font-size="11" font-weight="700" fill="${matches.length ? '#18191f' : '#fff'}">${symbols[step.room] ?? '?'}</text>`,
        `<text x="${left+220}" y="${y+4}" font-size="11">${escape((step.fromUnknown?'? → ':'')+(step.room === 'RestSite' ? 'Rest site' : step.room))} · c${step.column}${matches.length ? ' ★' : ''}</text>`);
      notes.forEach((line,i)=>out.push(`<text data-route-action="${step.act}:${step.row}:${step.column}" x="${left+220}" y="${y+21+i*14}" font-size="11" fill="#ffcc77">${escape(line)}</text>`));
      out.push('</g>');
    });
    const last = steps.at(-1).step;
    out.push(`<text x="${left+15}" y="${steps.at(-1).y-37}" font-size="11" fill="#e5bc59">${index < acts.length-1 ? 'Continue → Act ' + acts[index+1]+' (bottom)' : `Route ends at row ${last.row}, column ${last.column}`}</text>`,
      `<text x="${left+15}" y="${routeBottom+15}" font-size="11" fill="#e5bc59">Start here ↑ · row ${steps[0].step.row}, column ${steps[0].step.column}</text>`);
  });
  out.push(`<text x="22" y="${chartBottom+25}" font-size="15" font-weight="700">Required choices and conditions</text>`);
  (noteLines.length ? noteLines : ['No additional choices supplied.']).forEach((line,i) => out.push(`<text x="22" y="${chartBottom+49+i*19}" font-size="12" fill="#d7d0df">${escape(line)}</text>`));
  out.push('</g></svg>');
  return out.join('');
}
function mapRouteHighlight(act, witness) {
  const steps = (witness?.route ?? []).filter(step => step.act === act.index);
  const nodes = [...act.nodes, act.start, act.bossNode, ...(act.secondBossNode ? [act.secondBossNode] : [])];
  const key = node => `${node.col},${node.row}`;
  const keys = steps.map(step => `${step.column-1},${step.row}`);
  const found = new Map(nodes.map(node => [key(node),node]));
  if (keys.some(key => !found.has(key))) throw new Error(`The saved route does not match Act ${act.index}'s map. Check the lobby and unlock settings.`);
  const edges = new Set();
  for (let i=1;i<keys.length;i++) {
    if (!found.get(keys[i-1]).children.includes(keys[i])) throw new Error(`The saved route has a disconnected step in Act ${act.index}.`);
    edges.add(`${keys[i-1]}>${keys[i]}`);
  }
  // The witness starts at the first room in Act1; show its real connection from Neow too.
  if (keys.length && act.start.children.includes(keys[0])) {
    edges.add(`${key(act.start)}>${keys[0]}`); keys.unshift(key(act.start));
  }
  return {nodes:new Set(keys),edges,active:steps.length>0};
}
if (typeof module !== 'undefined') module.exports = {routeDiagramSvg,mapRouteHighlight,routeActionPlan,routeStreak};
