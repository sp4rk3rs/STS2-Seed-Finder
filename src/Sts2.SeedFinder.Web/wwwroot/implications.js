/* Shared form dependencies. Rebuild only generated rows; explicit criteria stay intact. */
function synchronizeImplications(state, catalog) {
  state.neow = (state.neow ?? []).filter(row => !row.impliedBy);
  state.ancients = (state.ancients ?? []).filter(row => !row.impliedBy);
  const notes = [];
  const applies = (row, slot) => row.require === 'all' || row.require === `p${slot + 1}`
    || state.players === 1 && row.require === 'any';
  const covers = (row, require) => row.require === require || row.require === 'all'
    || require === 'any' || state.players === 1;
  const addNeow = (relic, require, reason) => {
    if (!state.neow.some(row => row.relic === relic && covers(row, require)))
      state.neow.push({relic, require, cards: [], relics: [], curse: '', impliedBy: reason});
  };
  const neowRelics = [...(catalog.neowCurses ?? []), ...(catalog.neowPositives ?? []), ...(catalog.neowCoinFlip ?? [])];
  const custom = state.specializedOn || !!state.startingMode || !!state.allStarOn || !!state.otherModsOn
    || (state.charCards ?? []).length > 0;
  if (!custom) {
    (state.neowPicks ?? []).slice(0, state.players).forEach((relic, slot) => {
      if (relic && state.neowPickSet?.[slot]) addNeow(relic, `p${slot + 1}`, `P${slot + 1}'s Neow pick`);
    });
  }
  for (const want of state.runItems ?? []) {
    if (want.kind !== 'relic' || !want.item || want.item === 'any') continue;
    const require = want.slot < 0 ? 'any' : `p${want.slot + 1}`;
    if (!custom && neowRelics.some(relic => relic.slug === want.item))
      addNeow(want.item, require, 'the across-sources relic requirement');
    const sources = (catalog.ancients ?? []).filter(ancient => ancient.relics.some(relic => relic.slug === want.item));
    if (sources.length === 1) {
      const ancient = sources[0].id;
      if (!state.ancients.some(row => row.ancient === ancient && row.relic === want.item && covers(row, require)))
        state.ancients.push({ancient, relic: want.item, require, impliedBy: 'the across-sources relic requirement'});
    }
  }
  if (!custom) {
    const drawing = new Set((catalog.neowCardRelics ?? []).filter(relic => relic.draws !== 0).map(relic => relic.slug));
    for (let slot = 0; slot < state.players; slot++) {
      const candidates = [...new Set(state.neow.filter(row => row.relic && applies(row, slot)
        && drawing.has(row.relic)).map(row => row.relic))];
      if (candidates.length > 1) notes.push(`P${slot + 1} has several possible Neow relics; choose which one to take under Fight card rewards.`);
    }
    if (state.players > 1 && state.neow.some(row => row.require === 'any' && drawing.has(row.relic)))
      notes.push('A Neow requirement for any player does not identify whose rewards shift. Choose a specific player or set that player’s Neow pick below.');
  }
  // A positive map-specific criterion determines the map. Revert only our own previous fill.
  if (state.impliedAct1) {
    if (state.act1 === state.impliedAct1.value) state.act1 = state.impliedAct1.previous;
    delete state.impliedAct1;
  }
  const act = catalog.actContent?.find(act => act.act === 1);
  if (act && state.act1 === 'any') {
    let possible = [...act.maps];
    for (const row of state.bosses ?? []) {
      const boss = row.act === 1 && !row.exclude && act.bosses.find(boss => boss.slug === row.boss);
      if (boss) possible = possible.filter(map => boss.maps.includes(map));
    }
    for (const row of state.events ?? []) {
      const event = row.act === 1 && act.events.find(event => event.slug === row.event);
      if (event) possible = possible.filter(map => event.maps.includes(map));
    }
    if (possible.length === 1) {
      state.impliedAct1 = {previous: state.act1, value: possible[0]};
      state.act1 = possible[0];
      notes.push(`Act 1 map filled from the selected boss/event: ${possible[0]}.`);
    }
  }
  if (state.impliedAscension !== undefined) {
    if (state.ascension === 10) state.ascension = state.impliedAscension;
    delete state.impliedAscension;
  }
  const lastAct = catalog.actContent?.at(-1)?.act ?? 3;
  const bosses = new Set((state.bosses ?? []).filter(row => row.act === lastAct && !row.exclude && row.boss).map(row => row.boss));
  if (bosses.size > 1 && state.ascension < 10) {
    state.impliedAscension = state.ascension;
    state.ascension = 10;
    notes.push('Ascension filled to A10 because two different final-act bosses require Double Boss.');
  }
  return notes;
}

if (typeof module !== 'undefined') module.exports = {synchronizeImplications};
