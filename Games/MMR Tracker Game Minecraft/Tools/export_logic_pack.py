"""Export NeoForgeAP's minecraft.apworld using only Python's standard library.

Read the release's rules rather than maintaining a second handwritten rule list.
Python is needed for export only; the resulting pack is self-contained.
"""

from __future__ import annotations

import argparse
import ast
import json
from pathlib import Path
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "MMR Tracker Core" / "Tools"))
from logic_pack_builder import (
    TRUE, FALSE, all_of, any_of, negate, item, event, option_expression,
    configured_item, checked_locations, area_at_exit,
)


def symbol(name):
    return {"type": "symbol", "symbolId": name}


def toggle(name, value=True):
    return option_expression(name, value, "boolean")


def approach(name):
    return f"Structure entrance: {name}"


def over_overkill_in_pool():
    return {"type": "poolState", "entityKind": "location", "entityIds": ["Over-Overkill"]}


class RuleReader:
    def __init__(self, source, regions):
        self.functions = {node.name: node for node in ast.parse(source).body if isinstance(node, ast.FunctionDef)}
        self.destinations = dict(regions["mandatory_connections"] + regions["default_connections"])
        self.shuffled = dict(regions["default_connections"])
        self.location_references = set()

    def expression(self, node, variables=None):
        variables = variables or {}
        if isinstance(node, ast.Constant) and isinstance(node.value, bool):
            return TRUE if node.value else FALSE
        if isinstance(node, ast.Name) and node.id in variables:
            return variables[node.id]
        if isinstance(node, ast.BoolOp):
            combine = all_of if isinstance(node.op, ast.And) else any_of
            return combine(*(self.expression(value, variables) for value in node.values))
        if isinstance(node, ast.UnaryOp) and isinstance(node.op, ast.Not):
            return negate(self.expression(node.operand, variables))
        if isinstance(node, ast.Attribute) and ast.unparse(node.value) == "world.options":
            if node.attr == "include_hard_advancements":
                return over_overkill_in_pool()
            return toggle(node.attr)
        if isinstance(node, ast.Compare) and len(node.ops) == 1:
            if isinstance(node.left, ast.Call) and ast.unparse(node.left.func) == "combat_difficulty":
                result = option_expression("combat_difficulty", ast.literal_eval(node.comparators[0]))
                if isinstance(node.ops[0], ast.Eq):
                    return result
            if (ast.unparse(node.comparators[0]) == "world.options.exclude_locations.value"
                    and ast.literal_eval(node.left) == "Over-Overkill" and isinstance(node.ops[0], ast.NotIn)):
                return over_overkill_in_pool()
        if isinstance(node, ast.Call):
            name = ast.unparse(node.func)
            if name == "state.has":
                target = ast.literal_eval(node.args[0])
                if target in {"Blaze Rods", "Wither", "Ender Dragon"}:
                    return event(target)
                return item(target, ast.literal_eval(node.args[2]) if len(node.args) > 2 else 1)
            if name == "state.can_reach_region":
                return event(f"region:{ast.literal_eval(node.args[0])}")
            if name == "state.can_reach_location":
                target = ast.literal_eval(node.args[0])
                self.location_references.add(target)
                return event(f"location:{target}")
            if name == "has_structure_compass":
                entrance = ast.literal_eval(node.args[2])
                # Shuffled structures have their compass gate on the receiving side.
                return TRUE if entrance in self.shuffled else self.compass(self.destinations[entrance])
            if name in self.functions:
                return symbol(name)
        raise ValueError(f"Unsupported Minecraft rule at line {node.lineno}: {ast.unparse(node)}")

    def statements(self, body, variables=None):
        variables = dict(variables or {})
        for index, node in enumerate(body):
            if isinstance(node, ast.Assign) and len(node.targets) == 1 and isinstance(node.targets[0], ast.Name):
                variables[node.targets[0].id] = self.expression(node.value, variables)
            elif isinstance(node, ast.Return):
                return self.expression(node.value, variables)
            elif isinstance(node, ast.If):
                condition = self.expression(node.test, variables)
                remaining = body[index + 1:]
                return any_of(
                    all_of(condition, self.statements(node.body + remaining, variables)),
                    all_of(negate(condition), self.statements(node.orelse + remaining, variables)),
                )
            else:
                raise ValueError(f"Unsupported Minecraft statement at line {node.lineno}: {ast.unparse(node)}")
        raise ValueError("Minecraft rule has no return value")

    def compass(self, destination):
        return any_of(toggle("structure_compasses", False), item(f"Structure Compass ({destination})"))

    def read(self):
        lookup = next(node.value for node in self.functions["get_rules_lookup"].body if isinstance(node, ast.Assign))
        rules = {
            ast.literal_eval(kind): {ast.literal_eval(name): self.expression(rule.body)
                                    for name, rule in zip(entries.keys, entries.values)}
            for kind, entries in zip(lookup.keys, lookup.values)
        }
        helpers = {name: self.statements(function.body) for name, function in self.functions.items()
                   if name not in {"get_rules_lookup", "set_rules", "combat_difficulty", "has_structure_compass", "overworld_villager"}}
        # Village access alone is not enough when its shuffled source is in another dimension.
        self.location_references.add("Zombie Doctor")
        helpers["overworld_villager"] = any_of(
            event("location:Zombie Doctor"),
            all_of(event("region:Village"), any_of(
                area_at_exit(approach("Village"), "Overworld Structure 1"),
                area_at_exit(approach("Village"), "Overworld Structure 2"),
                all_of(symbol("has_diamond_pickaxe"), any_of(
                    area_at_exit(approach("Village"), "Nether Structure 1"),
                    area_at_exit(approach("Village"), "Nether Structure 2"))),
            )),
        )
        return rules, helpers


def options(location_count):
    def number(id, name, default, maximum):
        return {"type": "number", "id": id, "name": name, "default": default, "minimum": 0, "maximum": maximum}

    def boolean(id, name, default=False):
        return {"type": "boolean", "id": id, "name": name, "default": default}

    def choice(id, name, default, values):
        return {"type": "choice", "id": id, "name": name, "default": default,
                "choices": [{"value": key, "name": title} for key, title in values]}

    return [
        number("advancement_goal", "Advancement Goal", 40, location_count),
        number("egg_shards_required", "Dragon Egg Shards Required", 0, 50),
        choice("required_bosses", "Required Bosses", "ender_dragon",
               [("none", "None"), ("ender_dragon", "Ender Dragon"), ("wither", "Wither"), ("both", "Both")]),
        choice("combat_difficulty", "Combat Difficulty", "normal",
               [("easy", "Easy"), ("normal", "Normal"), ("hard", "Hard")]),
        boolean("structure_compasses", "Require Structure Compasses", True),
        boolean("death_link", "DeathLink (Bed Required for Adventure)"),
    ]


def build_pack(apworld):
    with zipfile.ZipFile(apworld) as archive:
        def read(name):
            return archive.read(f"minecraft/{name}").decode("utf-8")
        items = json.loads(read("data/items.json"))
        locations = json.loads(read("data/locations.json"))
        regions = json.loads(read("data/regions.json"))
        exclusions = json.loads(read("data/excluded_locations.json"))
        manifest = json.loads(read("archipelago.json"))
        reader = RuleReader(read("Rules.py"), regions)
    rules, symbols = reader.read()
    ids = {name: str(index) for index, name in enumerate(locations["all_locations"], 1)}
    for name, requirement in rules["locations"].items():
        symbols[f"rule:{name}"] = requirement

    areas = []
    event_regions = {"Blaze Rods": "Nether Fortress", "Ender Dragon": "The End", "Wither": "Nether Fortress"}
    for name, exits in regions["regions"]:
        checks = []
        events = [{"id": f"region:{name}"}]
        for location in locations["locations_by_region"].get(name, []):
            requirement = symbol(f"rule:{location}") if location in rules["locations"] else TRUE
            checks.append({"id": location, "name": location, "networkIds": [ids[location]],
                           "requirement": requirement,
                           "tags": ["advancement"] + [tag for tag, names in exclusions.items() if location in names]})
            if location in reader.location_references:
                events.append({"id": f"location:{location}", "requirement": requirement})
        for event_name, region in event_regions.items():
            if region == name:
                events.append({"id": event_name, "requirement": symbol(f"rule:{event_name}")})
        entrances = []
        for exit in exits:
            target = reader.destinations[exit]
            entrances.append({"id": exit, "name": exit, "targetAreaId": approach(target) if exit in reader.shuffled else target,
                              "canShuffle": exit in reader.shuffled,
                              "requirement": rules["entrances"].get(exit, TRUE)})
        areas.append({"id": name, "name": name, "isStart": name == "Menu",
                      "locations": checks, "events": events, "entrances": entrances})

    for destination in reader.shuffled.values():
        areas.append({"id": approach(destination), "name": approach(destination), "entrances": [
            {"id": f"Enter {destination}", "name": f"Enter {destination}",
             "targetAreaId": destination, "requirement": reader.compass(destination)}]})

    goal = all_of(
        checked_locations(locations["all_locations"], {"type": "option", "optionId": "advancement_goal"}),
        configured_item("Dragon Egg Shard", {"type": "option", "optionId": "egg_shards_required"}),
        any_of(option_expression("required_bosses", "none"), option_expression("required_bosses", "wither"), event("Ender Dragon")),
        any_of(option_expression("required_bosses", "none"), option_expression("required_bosses", "ender_dragon"), event("Wither")),
    )
    return {
        "schemaVersion": 1, "id": "minecraft-neoforge-ap", "gameId": "minecraft-neoforge",
        "name": "Minecraft (NeoForge Archipelago)", "version": manifest["world_version"],
        "areaOrder": [name for name, _ in regions["regions"]],
        "baseWorld": {"items": [
            {"id": name, "name": name, "networkIds": [str(index)],
             "tags": ["item"] + [tag for tag in ["progression", "useful", "trap"] if name in items[f"{tag}_items"]]}
            for index, name in enumerate(items["all_items"], 1)], "areas": areas},
        "options": options(len(ids)), "symbols": symbols,
        "objectives": [{"id": "win", "name": "Complete the advancement goal and reach the required bosses",
                        "requirement": goal, "requiredForCompletion": True}],
        "defaultTrackerState": {
            "entrancePoolModes": {exit: "randomized" for exit in reader.shuffled},
            "locationPoolModes": {name: "forcedJunk" for name in locations["all_locations"]
                                  if name in exclusions["hard"] + exclusions["unreasonable"] + exclusions["ender_dragon"]},
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("apworld", type=Path)
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parents[1] / "Logic Packs" / "Minecraft.logicpack.json")
    args = parser.parse_args()
    pack = build_pack(args.apworld)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(pack, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Exported {len(pack['baseWorld']['items'])} items and "
          f"{sum(len(area.get('locations', [])) for area in pack['baseWorld']['areas'])} locations to {args.output}")


if __name__ == "__main__":
    main()
