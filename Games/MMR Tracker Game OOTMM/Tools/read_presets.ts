import { PRESETS } from 'ootmm-presets';
import { Monitor, makeSettings, makeCosmetics, makeRandomSettings } from '@ootmm/core';
import { worldState, locationData } from '@ootmm/logic';
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import path from 'node:path';

function entranceTypes(s: any): string[] {
  const types = new Set<string>();
  const add = (...values: string[]) => values.forEach(x => types.add(x));
  if (s.erBoss !== 'none') add('boss');
  if (s.erGrottos !== 'none') add('grotto', 'grave');
  if (s.erDungeons !== 'none') {
    for (const [option, type] of Object.entries({ erMajorDungeons: 'dungeon', erMinorDungeons: 'dungeon-minor',
      erGanonCastle: 'dungeon-ganon', erGanonTower: 'dungeon-ganon-tower', erSpiderHouses: 'dungeon-sh',
      erPirateFortress: 'dungeon-pf', erBeneathWell: 'dungeon-btw', erIkanaCastle: 'dungeon-acoi',
      erSecretShrine: 'dungeon-ss', erMoon: 'dungeon-ctr' })) if (s[option]) add(type);
  }
  if (s.erRegions !== 'none') {
    add('region');
    if (s.erRegionsExtra) add('region-extra');
    if (s.erRegionsShortcuts) add('region-shortcut');
  }
  if (s.erOverworld !== 'none') {
    add('region', 'region-extra', 'region-shortcut', 'overworld');
    if (s.erPiratesWorld) add('overworld-pf', 'dungeon-pf');
  }
  if (s.erIndoors !== 'none') {
    if (s.erIndoorsMajor) add('indoors');
    if (s.erIndoorsExtra) add('indoors-extra');
    if (s.erIndoorsExtra && s.erPiratesWorld) add('indoors-pf');
    if (s.erIndoorsTelescopes) add('indoors-telescope');
    if (s.erIndoorsGameLinks) add('indoors-link');
  }
  if (s.erWarps !== 'none') {
    if (s.erWarps !== 'mmOnly' && !s.erOneWaysSongs) add('one-way-song');
    if (s.erWarps !== 'ootOnly' && !s.erOneWaysStatues) add('one-way-statue');
  }
  if (s.erOneWays !== 'none') {
    for (const [option, type] of Object.entries({ erOneWaysMajor: 'one-way', erOneWaysIkana: 'one-way-ikana',
      erOneWaysSongs: 'one-way-song', erOneWaysStatues: 'one-way-statue', erOneWaysOwls: 'one-way-owl',
      erOneWaysWoods: 'one-way-woods', erOneWaysWaterVoids: 'one-way-water-void' })) if (s[option]) add(type);
  }
  if (s.erWallmasters !== 'none') add('wallmaster');
  if (s.erSpawns === 'child' || s.erSpawns === 'both') add('spawn-child');
  if (s.erSpawns === 'adult' || s.erSpawns === 'both') add('spawn-adult');
  return [...types];
}

const pack = JSON.parse(readFileSync(process.argv[2], 'utf8').replace(/^\uFEFF/, ''));
const areas = [pack.baseWorld, ...pack.variantGroups.flatMap((g: any) => g.variants.map((v: any) => v.world)),
  ...pack.overlays.map((o: any) => o.world)].flatMap(w => w.areas);
const locations = new Map(areas.flatMap(a => a.locations).map(l => [l.id, l]));
const entrances = new Map(areas.flatMap(a => a.entrances).filter(e => e.canShuffle).map(e => [e.id, e]));
const output = [];
for (const [name, settings] of Object.entries(PRESETS) as [string, any][]) {
  console.error(`Exporting preset: ${name}`);
  // Random outcomes are not a preset. Keep those unresolved in the tracker.
  const poolSettings = makeSettings({ ...settings, players: 1, preCompletedDungeons: false,
    startingItems: Object.fromEntries(Object.entries(settings.startingItems).filter(([id]) => !id.endsWith('_BOTTLE_RANDOM'))) });
  // Cover the pack's alternative layouts, including inactive checks. Layouts
  // select logic; they must not leave the other layout's checks unrandomized.
  const states = [];
  for (const type of ['none', 'all'] as const) {
    states.push(await worldState(new Monitor({ onLog: () => {} }), {
      settings: makeSettings({ ...poolSettings, mqDungeons: { type }, jpLayouts: { type } }),
      cosmetics: makeCosmetics({}), random: makeRandomSettings({}), seed: 'tracker-preset', mode: 'create',
    }));
  }
  const values: any = {};
  for (const option of pack.options) {
    const parts = option.id.split('.');
    const raw = parts[0] === 'special' ? settings.specialConds[parts[1].toUpperCase()][parts[2]] : settings[option.id];
    if (raw === undefined || raw?.type?.startsWith('random') ||
        (raw === 'random' && ['startingAgeOot', 'startingAgeMm', 'clocksOot'].includes(option.id))) continue;
    values[option.id] = option.type === 'set'
      ? { type: 'set', mode: raw.type, values: raw.values ?? [], set: raw.set ?? [], unset: raw.unset ?? [] }
      : { type: option.type, value: raw };
  }
  // The pack builder converts these generator modes to stored price facts.
  for (const id of ['priceOotShops', 'priceOotScrubs', 'priceOotMerchants', 'priceMmShops', 'priceMmTingle'])
    values[id] = { type: 'choice', value: settings[id] };
  for (const trick of pack.tricks) values[trick.id] = { type: 'boolean', value: settings.tricks.includes(trick.id) || settings.glitches?.includes(trick.id) || false };
  const locationPoolModes: any = {};
  const present = new Set(states.flatMap(state => [...state.worlds[0].locations]));
  for (const state of states) {
    const fixed = new Set([...state.fixedLocations].map(x => locationData(x).id));
    for (const id of state.worlds[0].locations) if (locations.has(id) && !fixed.has(id)) locationPoolModes[id] = 'randomized';
  }
  for (const [id, location] of locations as any) if (location.kind === 'hint') locationPoolModes[id] = 'randomized';
  for (const id of settings.junkLocations) if (locations.has(id)) locationPoolModes[id] = 'forcedJunk';
  // Starting fairy rewards cannot also grant their vanilla fairy through an unrandomized check.
  for (const [id, location] of locations as any) {
    if (location.originalItemId?.startsWith('MM_STRAY_FAIRY_') && location.originalItemId !== 'MM_STRAY_FAIRY_TOWN' &&
        !present.has(id) && (settings.strayFairyChestShuffle === 'starting' || ['starting', 'removed'].includes(settings.strayFairyOtherShuffle)))
      locationPoolModes[id] = 'forcedJunk';
  }
  const shuffled = new Set(entranceTypes(settings).map(type => `entrance:${type}`));
  const entrancePoolModes = Object.fromEntries([...entrances as any].filter(([id, e]) => e.tags.some(t => shuffled.has(t))).map(([id]) => [id, 'randomized']));
  const startingItems = Object.fromEntries([...states[0].startingItems].filter(([item]) => item.player === 0).map(([item, count]) => [item.item.id, count]));
  if (settings.clocksMm && settings.progressiveClocks === 'separate' && !Object.keys(settings.startingItems).some(id => id.startsWith('MM_CLOCK'))) {
    for (const id of Object.keys(startingItems)) if (id.startsWith('MM_CLOCK')) delete startingItems[id];
  }
  const unresolved = Object.entries(settings).filter(([id, value]: any) => value === 'random' || value?.type?.startsWith('random') || (id.startsWith('price') && value === 'weighted')).map(([id]) => id);
  if (settings.preCompletedDungeons) unresolved.push('pre-completed dungeons and their rewards');
  if (Object.keys(settings.startingItems).some(id => id.endsWith('_BOTTLE_RANDOM'))) unresolved.push('random starting bottles');
  if (settings.clocksMm && settings.progressiveClocks === 'separate') unresolved.push('random starting clock');
  const defaultLocationPoolMode = Object.values(locationPoolModes).filter(mode => mode === 'randomized').length > locations.size / 2 ? 'randomized' : 'unrandomized';
  const poolOverrides = Object.fromEntries([...locations.keys()].map(id => [id, locationPoolModes[id] ?? 'unrandomized']).filter(([id, mode]) => mode !== defaultLocationPoolMode));
  output.push({ id: name, name,
    description: "From OoTMM's website presets. Existing seed placements are kept; a preset does not reveal item or entrance destinations."
      + (unresolved.length ? ` Random layout, age and OoT time selections keep your current logic choices. Import your spoiler or set these seed-specific values manually: ${unresolved.join(', ')}.` : ''),
    configuration: { values },
    trackerState: { defaultLocationPoolMode, defaultEntrancePoolMode: 'unrandomized', locationPoolModes: poolOverrides, entrancePoolModes, startingItems },
  });
}
mkdirSync(path.dirname(process.argv[3]), { recursive: true });
writeFileSync(process.argv[3], JSON.stringify(output, null, 2) + '\n');
console.log(`Wrote ${output.length} presets to ${process.argv[3]}`);
