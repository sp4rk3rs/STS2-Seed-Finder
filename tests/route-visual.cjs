const assert=require('node:assert/strict');
const {routeDiagramSvg,mapRouteHighlight,routeActionPlan}=require('../src/Sts2.SeedFinder.Web/wwwroot/route-visual.js');
const example=require('./route-example.json');
let svg=routeDiagramSvg(example,'EXAMPLE');
assert.equal((svg.match(/data-route-step=/g)||[]).length,35);
assert.equal((svg.match(/data-route-edge=/g)||[]).length,32);
for(const edge of svg.matchAll(/data-route-edge="\d+"[^>]*y1="([\d.]+)"[^>]*y2="([\d.]+)"/g))
  assert.ok(Number(edge[2])<Number(edge[1]),'Every route edge climbs upward');
assert.ok(svg.includes('Start at the bottom'));
for (const step of example.route) assert.ok(svg.includes(`data-route-step="${step.act}:${step.row}:${step.column}"`));
assert.ok(svg.includes('Route ends at row 2, column 3'));
assert.ok(svg.includes('Required relic, card, Ancient'));
assert.ok(routeDiagramSvg({route:[{act:1,row:1,column:4,room:'Monster',fromUnknown:true}],matches:[],instructions:[]}).includes('? → Monster'));
const deckPlan=routeActionPlan({route:[{act:1,row:1,column:4,room:'Monster'}],matches:[],
  instructions:['P1: at Neow, transform Bash into Anger with New Leaf.'],deckChecks:[{checked:true}]});
assert.ok(deckPlan.beforeActs.get(1).some(text=>text.includes('transform Bash')));
assert.ok(deckPlan.at.get('1:1:4').some(text=>text.includes('Skip card rewards to preserve the checked deck')));
const act={index:1,nodes:[{col:5,row:1,children:['4,2']},{col:4,row:2,children:['3,3']}],start:{col:3,row:0,children:['5,1']},bossNode:{col:3,row:3,children:[]}};
const witness={route:[{act:1,row:1,column:6,room:'Monster'},{act:1,row:2,column:5,room:'Shop'}],matches:[{act:1,row:2,column:5,instruction:'P1: buy <card> & relic',condition:'Have 100 gold'}],instructions:['Take a particular Neow relic.']};
const selected=mapRouteHighlight(act,witness);
assert.ok(selected.nodes.has('5,1'));assert.ok(selected.nodes.has('3,0'));assert.equal(selected.edges.size,2);
assert.ok(selected.edges.has('5,1>4,2'));assert.equal(selected.nodes.has('3,3'),false);
assert.equal(mapRouteHighlight(act,null).active,false);
assert.throws(()=>mapRouteHighlight(act,{route:[{act:1,row:7,column:1}]}),/does not match/);
assert.throws(()=>mapRouteHighlight(act,{route:[{act:1,row:1,column:6},{act:1,row:3,column:4}]}),/disconnected/);
svg=routeDiagramSvg(witness,'<test>');
assert.ok(svg.includes('&lt;test&gt;'));assert.ok(svg.includes('buy &lt;card&gt; &amp; relic'));assert.ok(svg.includes('Have 100 gold'));
console.log('PASS route visual: all 35 supplied nodes and 32 within-act edges; exact columns; partial Act3 stop; choices; escaping; real-map edges; mismatch rejection');
const choices={route:[{act:1,row:2,column:5,room:'Shop'},{act:1,row:3,column:4,room:'Treasure'},{act:1,row:4,column:4,room:'RestSite'},{act:2,row:0,column:4,room:'Ancient'}],
  matches:[
    {act:1,row:2,column:5,slot:0,kind:'card',item:'one',source:'Shop',goldCost:50,instruction:'Act 1, row 2, column 5: P1 buys One.'},
    {act:1,row:2,column:5,slot:0,kind:'relic',item:'two',source:'Shop',goldCost:100,instruction:'P1 buys Two.'},
    {act:1,row:2,column:5,slot:1,kind:'card',item:'three',source:'Shop',goldCost:75,instruction:'P2 buys Three.'}],
  instructions:['P1: take Hefty Tablet from Neow and accept its curse.',"At Act 2's Vakuu, P1 chooses Fiddle. Required deck condition: test.",'Skip unrelated relic rewards, leave non-target chest relics unclaimed, and use rest sites only to rest.','An unknown future instruction must be retained.']};
choices.matches.push({...choices.matches[0]});
let plan=routeActionPlan(choices);
assert.ok(plan.beforeActs.get(1).includes(choices.instructions[0]));
assert.ok(plan.at.get('2:0:4').includes(choices.instructions[1]));
assert.ok(plan.at.get('2:0:4').some(text=>text.includes('Take the listed options')));
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('P1: need at least 150 gold')));
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('P2: need at least 75 gold')));
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('Affordability not verified')));
assert.ok(plan.at.get('1:3:4').some(text=>text.includes('Everyone explicitly skips')));
assert.ok(plan.at.get('1:4:4').some(text=>text.includes('do not upgrade')));
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('Buy only the listed items')));
assert.ok(plan.general.includes(choices.instructions[3]));
choices.goldBudget=[{act:1,row:2,column:5,slot:0,goldBefore:200,requiredGold:150,goldAfter:50},
  {act:1,row:2,column:5,slot:1,goldBefore:120,requiredGold:75,goldAfter:45}];
plan=routeActionPlan(choices);
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('Arrive with 200 gold; spend 150; leave with 50')));
choices.goldBudget[0].goldAfter=49;
plan=routeActionPlan(choices);
assert.ok(plan.at.get('1:2:5').some(text=>text.includes('P1: need at least 150 gold') && text.includes('not verified')));
delete choices.goldBudget;
svg=routeDiagramSvg(choices);
assert.ok(svg.includes('Before entering this act'));assert.ok(svg.includes('data-route-action="1:2:5"'));
assert.ok(!svg.includes('undefined'));assert.ok(!svg.includes('NaN'));
choices.matches.push({act:1,row:2,column:5,slot:0,kind:'relic',item:'unknown',source:'Shop',instruction:'Unpriced relic.'});
plan=routeActionPlan(choices);assert.ok(plan.at.get('1:2:5').some(text=>text.includes('150 gold on arrival plus unpriced purchases')));
console.log('PASS inline actions: Neow before act, Ancient at room, separate player budgets, deduped basket sum, unknown prices, conditional affordability, chest/rest policy and unknown instruction preservation');
const allRooms={route:['Monster','Shop','Elite','Treasure','RestSite','Boss','Ancient','Unknown'].map((room,row)=>({act:1,row,column:1,room})),matches:[],instructions:[]};
const roomPlan=routeActionPlan(allRooms);
for(const step of allRooms.route)
  assert.ok(roomPlan.at.get(`${step.act}:${step.row}:${step.column}`).some(text=>text.startsWith('Room rules:')));
assert.ok(roomPlan.at.get('1:1:1').some(text=>text.includes('buy nothing')));
assert.ok(roomPlan.at.get('1:2:1').some(text=>text.includes('Skip all unlisted relic rewards')));
const optionalRelicPlan=routeActionPlan({...allRooms,relicRules:[{act:1,row:2,column:1,slot:1,item:'vajra',disposition:'Optional',reason:'Audited combat-only effect.'}]});
assert.ok(optionalRelicPlan.at.get('1:2:1').some(text=>text.includes('P2: optional elite relic') && text.includes('take or skip Vajra')));
assert.ok(optionalRelicPlan.at.get('1:2:1').some(text=>text.includes('Take or skip the explicitly optional relics')));
assert.ok(roomPlan.at.get('1:0:1').some(text=>text.includes('No specific card pick is required here')));
const requiredCard=routeActionPlan({...allRooms,matches:[{act:1,row:0,column:1,slot:0,kind:'card',item:'anger',source:'Normal combat',instruction:'P1 takes Anger.'}]});
assert.ok(requiredCard.at.get('1:0:1').some(text=>text.includes('card reward(s) named above')));
assert.ok(!requiredCard.at.get('1:0:1').some(text=>text.includes('No specific card pick')));
assert.ok(roomPlan.at.get('1:6:1').some(text=>text.includes('not supplied')));
assert.ok(roomPlan.at.get('1:7:1').some(text=>text.includes('not modeled')));
const targetChest=routeActionPlan({...allRooms,matches:[{act:1,row:3,column:1,slot:0,kind:'relic',item:'example',source:'Chest',instruction:'Assign the target to P1.'}]});
assert.ok(targetChest.at.get('1:3:1').some(text=>text.includes('Only the indicated players claim relics')));
const extraChest=routeActionPlan({...allRooms,relicRules:[
  {act:1,row:3,column:1,slot:1,item:'anchor',disposition:'Take',reason:'Preserve this owner’s later personal bag.'},
  {act:1,row:3,column:1,slot:-1,item:'war_paint',disposition:'Skip',reason:'Preserve the unclaimed-relic shuffle.'}]});
assert.ok(extraChest.at.get('1:3:1').some(text=>text.includes('P2: take Anchor from this chest')));
assert.ok(extraChest.at.get('1:3:1').some(text=>text.includes('Leave War Paint unclaimed')));
assert.ok(extraChest.at.get('1:3:1').some(text=>text.includes('Only the indicated players claim relics')));
assert.ok(!extraChest.at.get('1:3:1').some(text=>text.includes('Everyone explicitly skips')));
const coinElite=routeActionPlan({...allRooms,relicRules:[{act:1,row:2,column:1,slot:0,item:'old_coin',disposition:'Take',source:'Elite combat',reason:'Funding choice.'}]});
assert.ok(coinElite.at.get('1:2:1').some(text=>text.includes('take Old Coin from this elite reward') && text.includes('300 gold')));
assert.ok(coinElite.at.get('1:2:1').some(text=>text.includes('Take the relic(s) required above')));
assert.ok(!coinElite.at.get('1:2:1').some(text=>text.includes('No relic acquisition is required')));
const suppliedPlan=routeActionPlan(example);
for(const step of example.route) assert.ok(suppliedPlan.at.has(`${step.act}:${step.row}:${step.column}`));
console.log('PASS every room has explicit rules; unmarked shops/elites restricted, missing Ancient choices and unknown rooms remain unverified');
