"""Export the pinned OoTRR v0.6.2 sources to an ordinary, standalone logic pack.

Usage: py -3 export_logic_pack.py <ootrr source> [--ootrr <v0.6.2 CLI>]
The CLI is only needed to refresh schema/preset fixtures. No game dump is needed.
"""
from __future__ import annotations

import argparse
import collections
import copy
import json
import re
import subprocess
from pathlib import Path

from source_logic import Rules, load_logic, escape, TRUE, FALSE, all_of, any_of, negate, item

ROOT = Path(__file__).resolve().parents[1]
VERSION = '0.6.2'
REVISION = 'a32352fa311dea8abdacf10f2db770ea1beb1dd7'
WORLD = ['Overworld', 'Bosses', 'Deku Tree', 'Dodongos Cavern', 'Jabu Jabus Belly',
         'Forest Temple', 'Fire Temple', 'Water Temple', 'Shadow Temple', 'Spirit Temple',
         'Bottom of the Well', 'Ice Cavern', 'Gerudo Training Ground', 'Ganons Castle']


def write(path, data):
    def discriminators_first(value):
        if isinstance(value, dict):
            keys = (['type'] if 'type' in value else []) + [k for k in value if k != 'type']
            return {k: discriminators_first(value[k]) for k in keys}
        if isinstance(value, list):
            return [discriminators_first(v) for v in value]
        return value
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(discriminators_first(data), ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def typed(value):
    if isinstance(value, list):
        return {'type': 'set', 'mode': 'specific' if value else 'none', 'values': value}
    return {'type': 'boolean' if isinstance(value, bool) else 'number' if isinstance(value, int) else 'choice', 'value': value}


def prepare_schema(source, cli):
    path = ROOT / 'Data/SettingsSchema.json'
    if cli:
        schema = json.loads(subprocess.check_output([str(cli), 'settings-dump', '--compact'], encoding='utf-8'))
        # wire defaults can differ from the defaults shown by the UI. Obtain the
        # decoder's empty payload result from the same version, not a guessed list.
        from seed_codec import encode_empty
        wire = json.loads(subprocess.check_output([str(cli), 'settings-dump', '--decode', encode_empty(), '--compact'], encoding='utf-8'))['settings']
        for s in schema['settings']:
            s['wire_default'] = wire[s['id']]
        write(path, schema)
    return json.loads(path.read_text(encoding='utf-8'))


def source_metadata(source, schema):
    def read(name):
        return load_logic(source / 'data' / name)
    items = read('items.json')['items']
    shops = read('shops.json')
    for i in shops['items']:
        if i['name'] not in {x['name'] for x in items}:
            items.append({'name': i['name'], 'kind': 'Shop', 'adv': False, 'actor': i['actor']})
    vanilla = read('logic/vanilla.json')['locations']
    vanilla.update(read('remake_vanilla.json')['locations'])
    catalog = {}
    for f in ['locations.json', 'pots_catalog.json', 'rocks_catalog.json', 'pots_remake.json', 'free_remake.json']:
        catalog.update({x['name']: x for x in read(f)['locations']})
    for name, c in catalog.items():
        if name not in vanilla and c.get('vanilla'):
            vanilla[name] = c['vanilla']
    # The Data loader uses the remake catalog's reward when supplied.
    for name, c in catalog.items():
        if c.get('vanilla') and name in {x['name'] for x in read('free_remake.json')['locations']}:
            vanilla[name] = c['vanilla']
    text = (source / 'crates/core/src/start_items/table.rs').read_text(encoding='utf-8')
    groups = {m[0]: {'item': m[1], 'offset': int(m[2]), 'strip': m[3]}
              for m in re.findall(r'Group \{ id: "([^"]+)", logic: "([^"]+)", offset: (\d+), strip: Strip::(\w+)', text)}
    starts = {}
    for key, group, tier in re.findall(r'Opt \{ id: "([^"]+)", group: "([^"]+)", tier: (\d+)', text):
        g = groups[group]
        starts[key] = {**g, 'group': group, 'count': 10 if g['item'] == 'Magic Bean' else max(0, int(tier) - g['offset'])}
    songs = {a: b for a, b in re.findall(r'\("([^"]+)", "([^"]+)", "IsGet\.[^"]+"\)', text)}
    native_tiers = {}
    flows = {x['name']: x for x in read('flow_locations.json')['locations']}
    for name, reward in vanilla.items():
        tiers = next((i.get('tiers', []) for i in items if i['name'] == reward), [])
        row = flows.get(name, {})
        actors = {x.get('item') for x in row.get('edits', [])}
        ranks = {tiers.index(a) for a in actors if a in tiers}
        actor = row.get('item') or catalog.get(name, {}).get('item')
        native_tiers[name] = 999 if len(ranks) > 1 else tiers.index(actor) if actor in tiers else next(iter(ranks), 0)
    entrances = []
    ep = (source / 'crates/core/src/entr/pools.rs').read_text(encoding='utf-8')
    for block in ep.split('Conn {')[2:]:
        name = re.search(r'name: "([^"]+)"', block)
        entry = re.search(r'entry: \("([^"]+)", "([^"]+)"\)', block)
        exit_ = re.search(r'exit: \("([^"]+)", "([^"]+)"\)', block)
        if name and entry and exit_:
            entrances.append({'name': name[1], 'entry': list(entry.groups()), 'exit': list(exit_.groups())})
    metadata = {'version': VERSION, 'revision': REVISION, 'startingItems': starts, 'startingSongs': songs,
                'items': {i['name']: {'kind': i['kind'], 'advancement': i.get('adv', False)} for i in items},
                'entrances': entrances, 'shops': {k: shops[k] for k in ['bottle', 'bombs']},
                'vanilla': vanilla, 'nativeTiers': native_tiers}
    return items, vanilla, catalog, metadata


def assemble(source, schema, items, vanilla, catalog):
    regions = collections.OrderedDict()
    for file in WORLD:
        for r in load_logic(source / f'data/logic/World/{file}.json'):
            if r['region_name'] in regions:
                raise ValueError(f'Duplicate region {r["region_name"]}')
            regions[r['region_name']] = r
    rules = Rules(source, items, regions)
    # Source-only selectors describe world assembly. Importer derives these from
    # Plan::logic, rather than equating every UI setting with a logic setting.
    selectors = {'rock_spots': 'off', 'remake_pot_spots': 'off', 'remake_free_spots': 'off',
                 'skull_rules': 'off', 'potion_shop_checks': 'off'}
    rules.defaults.update(selectors)
    enabled = {}
    for file, selector in [('rocks_catalog.json', 'rock_spots'), ('pots_remake.json', 'remake_pot_spots'), ('free_remake.json', 'remake_free_spots')]:
        for row in load_logic(source / ('data/' + file))['locations']:
            requirement = row.get('rule')
            if requirement is None:
                who = 'is_adult' if row['age'] == 'adult' else 'is_child' if row['age'] == 'child' else ''
                requirement = ' and '.join(x for x in [who, 'can_cut_shrubs' if row['kind'] == 'grass' and who != 'is_adult' else ''] if x) or 'True'
            regions[row['region']].setdefault('locations', {})[row['name']] = requirement
            enabled[row['name']] = rules.option(selector, 'on')
    for name in ['Market Potion Shop Free Bottle', 'Market Potion Shop Red Potion']:
        regions['Market Potion Shop'].setdefault('locations', {})[name] = "'Zelda Met' and has_bottle"
        enabled[name] = rules.option('potion_shop_checks', 'on')
    strict = {x['name']: x['rule'] for x in load_logic(source / 'data/skull_names.json')['rules']}
    shop_data = load_logic(source / 'data/shops.json')
    shop_names = {x['name'] for x in shop_data['slots']}
    stock_choices = sorted({x['item'] for x in shop_data['slots']})
    facts, locations, areas, seen, stock_overlays, stock_areas = [], {}, [], set(), [], []
    physical_items = {i['name'] for i in items}
    assignable_kinds = sorted({i['kind'] for i in items})
    for name, r in regions.items():
        area = {'id': name, 'name': name, 'locations': [], 'events': [], 'entrances': []}
        if name == 'Root':
            area.update(isStart=True, initialStates=[{'age': 'child', 'ootTime': 'day'}, {'age': 'adult', 'ootTime': 'day'}])
        provides = r.get('provides_time', 'ALL' if r.get('time_passes') else '')
        times = ['day', 'night'] if provides == 'ALL' else ['day'] if provides == 'DAY' else ['night'] if provides == 'DAMPE' else []
        if times:
            area['stateExpansions'] = [{'dimensionId': 'ootTime', 'includedValues': times}]
        for raw, text in r.get('locations', {}).items():
            lid = raw if raw not in seen else raw + ' @ ' + name
            seen.add(raw)
            req = rules.parse(text, name)
            if raw in strict:
                req = rules.symbol(any_of(all_of(rules.option('skull_rules', 'strict'), rules.parse(strict[raw], name)),
                                         all_of(negate(rules.option('skull_rules', 'strict')), req)))
            linked_facts = []
            if raw in shop_names:
                for field, default, kind in [('price', 0, 'number'), ('bottle', False, 'boolean'), ('bombs', False, 'boolean')]:
                    fid = f'shop:{raw}:{field}'
                    linked_facts.append(fid)
                    facts.append({'id': fid, 'name': f'{raw} {field}', 'category': 'Shops', 'valueKind': kind,
                                  'summaryName': 'Price' if field == 'price' else '',
                                  'default': typed(default), **({'minimum': 0, 'maximum': 999} if kind == 'number' else {})})
                stock = vanilla.get(raw)
                if stock not in stock_choices:
                    stock_choices.append(stock)
                fid = f'shop:{raw}:stock'
                facts.append({'id': fid, 'name': f'{raw} Stock', 'category': 'Shops', 'valueKind': 'choice',
                              'summaryName': '',
                              'default': typed(stock), 'choices': [{'value': v, 'name': v} for v in stock_choices]})
                linked_facts.append(fid)
                def fact(field, val, comparison='equals'):
                    return {'type': 'fact', 'factId': f'shop:{raw}:{field}', 'comparison': comparison, 'value': typed(val)}
                req = rules.symbol(all_of(req,
                    any_of(fact('price', 200, 'lessThanOrEqual'), item('Progressive Wallet')),
                    any_of(fact('price', 500, 'lessThanOrEqual'), item('Progressive Wallet', 2)),
                    any_of(fact('bottle', False), rules.parse('has_bottle', name)),
                    any_of(fact('bombs', False), rules.parse("'Defeat King Dodongo'", name))))
                if name == 'Market Potion Shop':
                    req = rules.symbol(all_of(req, any_of(negate(rules.option('potion_shop_checks', 'on')), rules.parse('has_bottle', name))))
            original = vanilla.get(raw)
            if original and original not in physical_items:
                raise ValueError(f'{raw} has unknown vanilla item {original}')
            display = catalog.get(raw, {}).get('area') or r.get('dungeon') or r.get('scene') or name
            loc = {'id': lid, 'name': raw, 'displayArea': display, 'requirement': req, 'validItemTypes': assignable_kinds, 'tags': [catalog.get(raw, {}).get('kind', 'location')]}
            if original:
                loc['originalItemId'] = original
            if raw in enabled:
                loc['enabledWhen'] = enabled[raw]
            if linked_facts:
                loc['factIds'] = linked_facts
            if raw in shop_names:
                # Overlays replace whole graph areas. Giving each shelf its own
                # one-check area lets its vanilla stock vary independently while
                # keeping the native physical item and ordinary pool behavior.
                sid = 'ootrr:shop:' + raw
                shelf = {'id': sid, 'name': name, 'locations': [loc]}
                stock_areas.append(shelf)
                area['entrances'].append({'id': name + ' -> ' + sid, 'name': raw, 'targetAreaId': sid})
                for reward in stock_choices:
                    stock_overlays.append({'id': sid + ':' + reward,
                        'selectedWhen': {'type': 'fact', 'factId': f'shop:{raw}:stock', 'comparison': 'equals', 'value': typed(reward)},
                        'world': {'areas': [{**shelf, 'locations': [{**loc, 'originalItemId': reward}]}]}})
            else:
                area['locations'].append(loc)
            locations[lid] = {'area': name, 'originalItem': original, 'kind': catalog.get(raw, {}).get('kind', ''), 'optional': raw in enabled}
        for eid, text in r.get('events', {}).items():
            area['events'].append({'id': eid, 'requirement': rules.parse(text, name)})
        for target, text in r.get('exits', {}).items():
            eid = f'{name} -> {target}'
            area['entrances'].append({'id': eid, 'name': eid, 'targetAreaId': target, 'requirement': rules.parse(text, name)})
        areas.append(area)
    # at()/here() add ordinary logical events in the referenced area. Source events
    # are global milestones; explicit age predicates stay inside the subrule.
    for area in areas:
        area['events'].extend(regions[area['id']].get('_subevents', []))
    for d in ['Fire Temple', 'Water Temple', 'Spirit Temple']:
        # Upstream keeps an implicit missing vanilla key; shuffled layouts require
        # the full physical key count via the corresponding helpers.
        rules.option(d.split()[0].lower() + '_key_layout', 'shuffled')
    options, tricks = [], []
    for order, oid in enumerate(sorted(rules.used_options)):
        default = rules.defaults[oid]
        base = {'id': oid, 'name': oid.replace('_', ' ').replace(':', ' / ').title(), 'order': order, 'category': 'Logic'}
        if isinstance(default, bool):
            definition = {**base, 'type': 'boolean', 'default': default}
            if oid.startswith(('logic_', 'glitch_', 'adv_')):
                definition.pop('type')
                definition['category'] = 'Techniques'
                tricks.append(definition)
                continue
        elif isinstance(default, int):
            definition = {**base, 'type': 'number', 'default': default, 'minimum': 0, 'maximum': max(999, default)}
        elif isinstance(default, list):
            values = sorted(set(default) | {v for v in rules.option_values.get(oid, set()) if isinstance(v, str)})
            definition = {**base, 'type': 'set', 'default': typed(default), 'choices': [{'value': v, 'name': v} for v in values]}
        elif isinstance(default, str):
            values = sorted({default} | {v for v in rules.option_values.get(oid, set()) if isinstance(v, str)})
            if oid == 'open_forest':
                values = sorted(set(values) | {'closed_deku'})
            definition = {**base, 'type': 'choice', 'default': default, 'choices': [{'value': v, 'name': v.replace('_', ' ').title()} for v in values]}
        else:
            raise ValueError(f'Unsupported option {oid}: {default}')
        options.append(definition)
    pack = {'schemaVersion': 1, 'id': 'ootrr', 'gameId': 'ootrr', 'name': 'Ocarina of Time Remake Randomizer', 'version': VERSION,
            'baseWorld': {'items': [{'id': i['name'], 'name': i['name'], 'validStartingItem': not i['name'].startswith('Buy '), 'tags': [i['kind']]} for i in items], 'areas': areas + stock_areas},
            'overlays': stock_overlays,
            'stateDimensions': [{'id': 'age', 'values': ['child', 'adult'], 'defaultValue': 'child'},
                                {'id': 'ootTime', 'values': ['day', 'night'], 'defaultValue': 'day'}],
            'options': options, 'tricks': tricks, 'symbols': rules.symbols, 'resolvedFactDefinitions': facts + [
                {'id': 'ootrr:' + key, 'name': 'OoTRR ' + key.title(), 'valueKind': 'choice', 'default': typed(''), 'category': 'Seed'} for key in ['seed', 'checksum']],
            'objectives': [{'id': 'ootrr:complete', 'name': 'Defeat Ganon', 'requirement': rules.parse('Triforce', 'Root')}],
            'defaultTrackerState': {'defaultLocationPoolMode': 'unrandomized', 'defaultEntrancePoolMode': 'unrandomized'}}
    return pack, locations, rules


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('source', type=Path)
    ap.add_argument('--ootrr', type=Path)
    args = ap.parse_args()
    source = args.source.resolve()
    if f'version = "{VERSION}"' not in (source / 'Cargo.toml').read_text():
        raise ValueError('This exporter supports OoTRR v0.6.2')
    schema = prepare_schema(source, args.ootrr)
    items, vanilla, catalog, metadata = source_metadata(source, schema)
    pack, locations, rules = assemble(source, schema, items, vanilla, catalog)
    metadata['locations'] = locations
    targets = load_logic(source / 'data/tracker_targets.json')['targets']
    by_hash = {}
    for name, row in catalog.items():
        if name in locations:
            for ref in row.get('refs', []):
                by_hash.setdefault(ref['hash'], set()).add(name)
    metadata['trackerTargets'] = {}
    for target in targets:
        name = next((n for n in [target.get('ootr'), target['name']] if n in locations), None)
        if name is None:
            candidates = by_hash.get(target['id'].split(':')[-1], set())
            if len(candidates) == 1:
                name = next(iter(candidates))
        if name:
            metadata['trackerTargets'][target['id']] = {'location': name, 'how': target['how'], 'grade': target.get('grade')}
    metadata['trackerKinds'] = sorted({t['kind'] for t in targets})
    metadata['logicDefaults'] = rules.defaults
    metadata['logicOptionIds'] = [x['id'] for x in pack['options']] + [x['id'] for x in pack['tricks']]
    for c in metadata['entrances']:
        a, b = c['entry']
        x, y = c['exit']
        for area in pack['baseWorld']['areas']:
            for e in area.get('entrances', []):
                if e['id'] in [f'{a} -> {b}', f'{x} -> {y}']:
                    e['canShuffle'] = True
                    e['reverseEntranceId'] = f'{x} -> {y}' if e['id'] == f'{a} -> {b}' else f'{a} -> {b}'
    if args.ootrr:
        # Keep actual upstream seed fixtures for importer and reachability tests.
        for preset in schema['presets']:
            pid = preset['id']
            fixture = ROOT / f'Tests/Fixtures/{pid}.ootrr'
            fixture.parent.mkdir(parents=True, exist_ok=True)
            run = subprocess.run([str(args.ootrr), 'generate', pid, 'tracker-integration-' + pid, str(fixture), '--spoiler', str(fixture.with_suffix('.txt'))], capture_output=True, text=True)
            if run.returncode:
                # Some shipped UI presets contain settings that v0.6.2 itself
                # refuses to generate. They cannot be used as validation seeds.
                print(f'Skipping upstream preset {pid}: {run.stderr.strip()}')
    default = json.loads((ROOT / 'Tests/Fixtures/default.ootrr').read_text(encoding='utf-8'))
    pack['defaultTrackerState']['locationPoolModes'] = {k: 'randomized' for k in default['placements']}
    pack['presets'] = []
    for pid, title in [('default', 'Default'), ('keysanity', 'Keysanity')]:
        fixture = json.loads((ROOT / f'Tests/Fixtures/{pid}.ootrr').read_text(encoding='utf-8'))
        values = {key: typed(rules.defaults[key]) for key in metadata['logicOptionIds']}
        if pid == 'keysanity':
            for dungeon in ['fire', 'water', 'spirit']:
                values[dungeon + '_key_layout'] = typed('shuffled')
        pack['presets'].append({'id': 'ootrr:' + pid, 'name': title,
            'description': f'Supported OoTRR 0.6.2 {title} settings and item pool.',
            'configuration': {'values': values},
            'trackerState': {'defaultLocationPoolMode': 'unrandomized', 'defaultEntrancePoolMode': 'unrandomized',
                             'locationPoolModes': {k: 'randomized' for k in fixture['placements']}}})
    write(ROOT / 'Data/SourceMetadata.json', metadata)
    write(ROOT / 'Logic Packs/OOTRR.logicpack.json', pack)
    for filename in ['LICENSE', 'NOTICE']:
        (ROOT / 'Data' / ('OOTRR-' + filename)).write_text((source / filename).read_text(encoding='utf-8'), encoding='utf-8')
    print(f'Exported {len(items)} items, {len(locations)} checks, {len(pack["baseWorld"]["areas"])} areas, {len(rules.subrules)} at/here events')


if __name__ == '__main__':
    main()
