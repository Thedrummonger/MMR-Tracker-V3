"""Export the Banjo-Tooie Archipelago world to an MMR Tracker logic pack.

This tool deliberately lives with the game integration. It needs an Archipelago
checkout and its Python environment only while regenerating the checked-in pack.
The tracker does not execute Python at runtime.
"""

from __future__ import annotations

import argparse
import ast
import hashlib
import inspect
import json
import os
import re
import sys
import textwrap
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable, Iterable


sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "MMR Tracker Core" / "Tools"))
from logic_pack_builder import (
    TRUE, FALSE, all_of, any_of, negate, unique,
    option_expression,
    item, event, configured_item,
)


LOGIC_EXPRESSION_TYPES = {
    "constant", "all", "any", "not", "item", "configuredItem", "itemGroup",
    "itemGroupSum", "configuredItemGroup", "event", "state", "stateConstraint",
    "option", "fact", "poolState", "symbol",
}


def is_logic_expression(value: Any) -> bool:
    if not isinstance(value, dict) or value.get("type") not in LOGIC_EXPRESSION_TYPES:
        return False
    if value["type"] == "constant":
        return isinstance(value.get("value"), bool)
    if value["type"] in {"option", "fact"}:
        return "comparison" in value
    return True


def linked_fact_ids(value: Any) -> Iterable[str]:
    """Facts in this source rule, including integer thresholds before symbol chunking."""
    if isinstance(value, dict):
        if value.get("type") == "fact":
            yield value["factId"]
        for child in value.values():
            yield from linked_fact_ids(child)
    elif isinstance(value, list):
        for child in value:
            yield from linked_fact_ids(child)


def chunk_deep_expressions(pack: dict[str, Any], limit: int = 5) -> dict[str, Any]:
    """Keep generated predicates below System.Text.Json's depth limit.

    Archipelago's legacy Python rules can inline a long chain of helper methods.
    Symbols preserve the exact expression while splitting its serialized tree into
    independently deserialized pieces.
    """

    symbols: dict[str, dict[str, Any]] = {}

    def symbol_for(expression: dict[str, Any]) -> dict[str, Any]:
        raw = json.dumps(expression, sort_keys=True, separators=(",", ":"))
        symbol_id = f"BT_EXPR_{hashlib.sha256(raw.encode()).hexdigest()[:20].upper()}"
        if symbol_id not in symbols:
            symbols[symbol_id] = descend(expression, 0)
        return {"type": "symbol", "symbolId": symbol_id}

    def chunk(expression: dict[str, Any], depth: int = 0) -> dict[str, Any]:
        if depth >= limit:
            return symbol_for(expression)
        return descend(expression, depth)

    def descend(value: Any, depth: int) -> Any:
        if isinstance(value, dict):
            return {
                key: chunk(child, depth + 1)
                if key == "term" and is_logic_expression(child)
                else [
                    chunk(entry, depth + 1)
                    if key == "terms" and is_logic_expression(entry)
                    else descend(entry, depth + 1)
                    for entry in child
                ] if isinstance(child, list)
                else descend(child, depth + 1)
                for key, child in value.items()
            }
        if isinstance(value, list):
            return [descend(child, depth + 1) for child in value]
        return value

    result = pack
    for area in result["baseWorld"]["areas"]:
        for location in area["locations"]:
            location["requirement"] = symbol_for(location["requirement"])
        for event in area["events"]:
            event["requirement"] = symbol_for(event["requirement"])
        for entrance in area["entrances"]:
            entrance["requirement"] = symbol_for(entrance["requirement"])
    for objective in result["objectives"]:
        objective["requirement"] = symbol_for(objective["requirement"])
    result["symbols"] = symbols
    return result


@dataclass(frozen=True)
class Atom:
    kind: str
    name: str
    minimum: int = 1

    def expression(self, ids: "Ids") -> dict[str, Any]:
        if self.kind == "item":
            return item(ids.item(self.name), self.minimum)
        if self.kind == "region":
            return event(ids.region_event(self.name))
        if self.kind == "location":
            return event(ids.location_event(self.name))
        raise ValueError(f"Unsupported atom kind: {self.kind}")


@dataclass(frozen=True)
class OptionRef:
    """A tracker-visible Archipelago option encountered while tracing a rule."""

    name: str
    kind: str
    value_names: tuple[tuple[int, str], ...] = ()

    def option_value(self, value: Any) -> dict[str, Any]:
        if self.kind == "boolean":
            return {"type": "boolean", "value": bool(value)}
        if self.kind == "number":
            return {"type": "number", "value": int(value)}
        names = dict(self.value_names)
        return {"type": "choice", "value": names[int(value)]}

    def expression(self, comparison: str, value: Any) -> dict[str, Any]:
        return {
            "type": "option",
            "optionId": self.name,
            "comparison": comparison,
            "value": self.option_value(value),
        }


class NeedAtom(Exception):
    def __init__(self, atom: Atom) -> None:
        self.atom = atom


class Query:
    def __init__(self, atom: Atom, assignments: dict[Atom, bool]) -> None:
        self.atom = atom
        self.assignments = assignments

    def __bool__(self) -> bool:
        if self.atom not in self.assignments:
            raise NeedAtom(self.atom)
        return self.assignments[self.atom]


class SymbolicCount:
    def __init__(self, terms: dict[str, int], assignments: dict[Atom, bool]) -> None:
        self.terms = terms
        self.assignments = assignments

    def __mul__(self, factor: int) -> "SymbolicCount":
        return SymbolicCount({name: weight * factor for name, weight in self.terms.items()}, self.assignments)

    __rmul__ = __mul__

    def __add__(self, other: "SymbolicCount | int") -> "SymbolicCount":
        result = dict(self.terms)
        if isinstance(other, SymbolicCount):
            for name, weight in other.terms.items():
                result[name] = result.get(name, 0) + weight
        elif other:
            raise ValueError("Constant offsets in item totals are not supported")
        return SymbolicCount(result, self.assignments)

    __radd__ = __add__

    def __ge__(self, minimum: int) -> Query:
        encoded = ";".join(f"{name}={weight}" for name, weight in sorted(self.terms.items()))
        return Query(Atom("weighted", encoded, minimum), self.assignments)


class SymbolicState:
    def __init__(self, assignments: dict[Atom, bool]) -> None:
        self.assignments = assignments

    def has(self, name: str, _player: int, count: int = 1) -> Query:
        return Query(Atom("item", name, int(count)), self.assignments)

    def count(self, name: str, _player: int) -> SymbolicCount:
        return SymbolicCount({name: 1}, self.assignments)

    def can_reach_region(self, name: str, _player: int) -> Query:
        return Query(Atom("region", name), self.assignments)

    def can_reach_location(self, name: str, _player: int) -> Query:
        return Query(Atom("location", name), self.assignments)


class Ids:
    def __init__(self) -> None:
        self.item_ids: dict[str, str] = {}
        self.region_ids: dict[str, str] = {}
        self.location_ids: dict[str, str] = {}

    @staticmethod
    def clean(prefix: str, name: str) -> str:
        text = re.sub(r"[^A-Za-z0-9]+", "_", name).strip("_").upper()
        return f"{prefix}_{text}"

    def item(self, name: str) -> str:
        return self.item_ids[name]

    def region(self, name: str) -> str:
        return self.region_ids[name]

    def location(self, name: str) -> str:
        return self.location_ids[name]

    def region_event(self, name: str) -> str:
        return f"REACHED_{self.region(name)}"

    def location_event(self, name: str) -> str:
        return f"REACHED_{self.location(name)}"


class RuleExporter:
    def __init__(self, ids: Ids, item_limits: dict[str, int]) -> None:
        self.ids = ids
        self.item_limits = item_limits
        self.cache: dict[tuple[int, frozenset[tuple[Atom, bool]]], dict[str, Any]] = {}

    def export(self, rule: Callable[[Any], Any]) -> dict[str, Any]:
        self.visits = 0
        return self._walk(rule, {})

    def _walk(self, rule: Callable[[Any], Any], assignments: dict[Atom, bool]) -> dict[str, Any]:
        self.visits += 1
        if self.visits > 100_000:
            raise RuntimeError(f"Rule trace exceeded 100,000 branches: {rule}")
        key = (id(rule), frozenset(assignments.items()))
        if key in self.cache:
            return self.cache[key]
        try:
            result = rule(SymbolicState(assignments))
            value = bool(result)
            expression = TRUE if value else FALSE
        except NeedAtom as branch:
            atom = branch.atom
            if atom.kind == "weighted":
                expression = self._weighted(atom)
            else:
                low_values = dict(assignments)
                low_values[atom] = False
                high_values = dict(assignments)
                high_values[atom] = True
                low = self._walk(rule, low_values)
                high = self._walk(rule, high_values)
                condition = atom.expression(self.ids)
                if low == high:
                    expression = low
                elif low == FALSE:
                    expression = all_of(condition, high)
                elif high == TRUE:
                    expression = any_of(condition, low)
                else:
                    expression = any_of(all_of(condition, high), all_of(negate(condition), low))
        self.cache[key] = expression
        return expression

    def _weighted(self, atom: Atom) -> dict[str, Any]:
        weights = dict(part.rsplit("=", 1) for part in atom.name.split(";"))
        weighted = {name: int(value) for name, value in weights.items()}
        names = sorted(weighted)
        alternatives: list[dict[str, Any]] = []

        def visit(index: int, remaining: int, requirements: list[dict[str, Any]]) -> None:
            if remaining <= 0:
                alternatives.append(all_of(*requirements))
                return
            if index >= len(names):
                return
            name = names[index]
            weight = weighted[name]
            maximum = self.item_limits.get(name, (remaining + weight - 1) // weight)
            for count in range(maximum + 1):
                next_requirements = list(requirements)
                if count:
                    next_requirements.append({"type": "item", "itemId": self.ids.item(name), "minimum": count})
                visit(index + 1, remaining - count * weight, next_requirements)

        visit(0, atom.minimum, [])
        # Remove alternatives made strictly more demanding by another alternative.
        normalized: list[tuple[dict[str, int], dict[str, Any]]] = []
        for expression in alternatives:
            terms = expression.get("terms", [expression]) if expression != TRUE else []
            counts = {term["itemId"]: term["minimum"] for term in terms if term.get("type") == "item"}
            normalized.append((counts, expression))
        kept = [
            expression
            for index, (counts, expression) in enumerate(normalized)
            if not any(
                other_index != index
                and all(counts.get(item, 0) >= amount for item, amount in other.items())
                for other_index, (other, _) in enumerate(normalized)
            )
        ]
        return any_of(*kept)


class LinearCount:
    def __init__(self, terms: dict[str, int]) -> None:
        self.terms = terms

    def multiply(self, factor: int) -> "LinearCount":
        return LinearCount({name: weight * factor for name, weight in self.terms.items()})

    def add(self, other: "LinearCount") -> "LinearCount":
        terms = dict(self.terms)
        for name, weight in other.terms.items():
            terms[name] = terms.get(name, 0) + weight
        return LinearCount(terms)


STATE = object()


class AstRuleExporter:
    """Converts the legacy predicates directly from their Python syntax trees."""

    def __init__(
        self,
        ids: Ids,
        item_limits: dict[str, int],
        option_refs: dict[int, OptionRef],
        world_unlocks: dict[str, tuple[str, int]],
        world_costs: Callable[[int], dict[str, Any]],
        pool_refs: dict[str, tuple[str, list[str], str]],
    ) -> None:
        self.ids = ids
        self.item_limits = item_limits
        self.option_refs = option_refs
        self.world_unlocks = world_unlocks
        self.world_costs = world_costs
        self.pool_refs = pool_refs
        self.cache: dict[tuple[Any, ...], dict[str, Any]] = {}
        self.active: set[tuple[Any, ...]] = set()

    def export(self, rule: Callable[[Any], Any]) -> dict[str, Any]:
        return self._call(rule, ())

    def _call(self, rule: Callable[..., Any], args: tuple[Any, ...]) -> dict[str, Any]:
        function = rule.__func__ if inspect.ismethod(rule) else rule
        owner = rule.__self__ if inspect.ismethod(rule) else None
        key = (function, id(owner), *args)
        if key in self.cache:
            return self.cache[key]
        if key in self.active:
            raise ValueError(f"Recursive rule is not supported: {rule}")
        self.active.add(key)
        try:
            name = getattr(function, "__name__", "")
            if name == "check_notes":
                silo = args[0]
                result = self._configured_notes(silo)
            elif name == "check_solo_moves":
                move = args[0]
                result = all_of(self._item(move), self._call(owner.split_up, ())) if move in owner.solo_moves else FALSE
            elif name == "set_world_requirement":
                location_id = args[0]
                result = self._configured_item("Jiggy", self.world_costs(int(location_id) - 1230943))
            elif name in self.world_unlocks:
                unlock_item, level = self.world_unlocks[name]
                randomized = self._pool_option(
                    "randomize_worlds",
                    [self.ids.location(f"World {level} Unlocked")],
                )
                result = any_of(
                    all_of(randomized, self._item(unlock_item)),
                    all_of(negate(randomized), self._configured_item("Jiggy", self.world_costs(level))),
                )
            else:
                if name == "<lambda>":
                    source = textwrap.dedent(inspect.getsource(function))
                    candidate = source[source.index("lambda"):].strip()
                    while candidate:
                        try:
                            node = ast.parse(candidate, mode="eval").body
                            break
                        except SyntaxError:
                            candidate = candidate[:-1].rstrip()
                    else:
                        raise ValueError(f"Could not parse lambda source: {source}")
                    if not isinstance(node, ast.Lambda):
                        node = next((value for value in ast.walk(node) if isinstance(value, ast.Lambda)), None)
                    if not isinstance(node, ast.Lambda):
                        raise ValueError(f"Expected lambda source, got: {source}")
                    body = node.body
                else:
                    source = textwrap.dedent(inspect.getsource(function))
                    tree = ast.parse(source)
                    node = next(value for value in tree.body if isinstance(value, ast.FunctionDef))
                    body = node.body
                closure = inspect.getclosurevars(function)
                env = dict(function.__globals__)
                env.update(closure.globals)
                env.update(closure.nonlocals)
                if owner is not None:
                    env["self"] = owner
                bound = inspect.signature(rule).bind(STATE, *args)
                bound.apply_defaults()
                env.update(bound.arguments)
                result = self._eval(body, env) if isinstance(body, list) else self._logic(self._expr(body, env))
            self.cache[key] = result
            return result
        finally:
            self.active.remove(key)

    def _eval(self, statements: list[ast.stmt], env: dict[str, Any]) -> dict[str, Any]:
        if not statements:
            raise ValueError("Rule completed without returning a value")
        statement, remaining = statements[0], statements[1:]
        if isinstance(statement, ast.Return):
            return self._logic(self._expr(statement.value, env))
        if isinstance(statement, (ast.Assign, ast.AnnAssign)):
            target = statement.targets[0] if isinstance(statement, ast.Assign) else statement.target
            if not isinstance(target, ast.Name):
                raise ValueError(f"Unsupported assignment target: {ast.unparse(target)}")
            updated = dict(env)
            updated[target.id] = self._expr(statement.value, env)
            return self._eval(remaining, updated)
        if isinstance(statement, ast.AugAssign):
            if not isinstance(statement.target, ast.Name) or not isinstance(statement.op, ast.Add):
                raise ValueError(f"Unsupported augmented assignment: {ast.unparse(statement)}")
            updated = dict(env)
            updated[statement.target.id] = self._add(env[statement.target.id], self._expr(statement.value, env))
            return self._eval(remaining, updated)
        if isinstance(statement, ast.If):
            condition = self._expr(statement.test, env)
            if isinstance(condition, bool):
                selected = statement.body if bool(condition) else statement.orelse
                return self._eval([*selected, *remaining], dict(env))
            then = self._eval([*statement.body, *remaining], dict(env))
            otherwise = self._eval([*statement.orelse, *remaining], dict(env))
            logic = self._logic(condition)
            return any_of(all_of(logic, then), all_of(negate(logic), otherwise))
        if isinstance(statement, ast.Raise):
            raise ValueError(f"Reached unsupported source branch: {ast.unparse(statement)}")
        raise ValueError(f"Unsupported rule statement: {type(statement).__name__}: {ast.unparse(statement)}")

    def _expr(self, node: ast.expr | None, env: dict[str, Any]) -> Any:
        if node is None:
            return None
        if isinstance(node, ast.Constant):
            return node.value
        if isinstance(node, ast.Name):
            return env[node.id]
        if isinstance(node, ast.Attribute):
            base = self._expr(node.value, env)
            if base is STATE:
                return (STATE, node.attr)
            if node.attr == "value" and id(base) in self.option_refs:
                return self.option_refs[id(base)]
            return getattr(base, node.attr)
        if isinstance(node, ast.Call):
            function = self._expr(node.func, env)
            args = tuple(self._expr(value, env) for value in node.args)
            if isinstance(function, tuple) and function[0] is STATE:
                method = function[1]
                if method == "has":
                    return self._item(args[0], args[2] if len(args) > 2 else 1)
                if method == "count":
                    return LinearCount({args[0]: 1})
                if method == "can_reach_region":
                    return {"type": "event", "eventId": self.ids.region_event(args[0]), "required": True}
                if method == "can_reach_location":
                    return {"type": "event", "eventId": self.ids.location_event(args[0]), "required": True}
                raise ValueError(f"Unsupported CollectionState method: {method}")
            if inspect.ismethod(function) and function.__self__.__class__.__name__.endswith("Rules"):
                state_args = args[1:] if args and args[0] is STATE else args
                return self._call(function, state_args)
            if inspect.isfunction(function) and (function.__name__ == "<lambda>" or "banjo_tooie" in (function.__module__ or "")):
                state_args = args[1:] if args and args[0] is STATE else args
                return self._call(function, state_args)
            return function(*args)
        if isinstance(node, ast.BoolOp):
            values = [self._logic(self._expr(value, env)) for value in node.values]
            return all_of(*values) if isinstance(node.op, ast.And) else any_of(*values)
        if isinstance(node, ast.UnaryOp) and isinstance(node.op, ast.Not):
            value = self._expr(node.operand, env)
            return not value if isinstance(value, bool) else negate(self._logic(value))
        if isinstance(node, ast.Compare):
            left = self._expr(node.left, env)
            result: Any = True
            for operator, comparator_node in zip(node.ops, node.comparators):
                right = self._expr(comparator_node, env)
                comparison = self._compare(left, operator, right)
                result = comparison if result is True else all_of(self._logic(result), self._logic(comparison))
                left = right
            return result
        if isinstance(node, ast.BinOp):
            left = self._expr(node.left, env)
            right = self._expr(node.right, env)
            if isinstance(node.op, ast.Add):
                return self._add(left, right)
            if isinstance(node.op, ast.Mult):
                if isinstance(left, LinearCount) and isinstance(right, int):
                    return left.multiply(right)
                if isinstance(right, LinearCount) and isinstance(left, int):
                    return right.multiply(left)
                return left * right
            raise ValueError(f"Unsupported binary operator: {ast.unparse(node)}")
        if isinstance(node, ast.IfExp):
            condition = self._expr(node.test, env)
            if isinstance(condition, bool):
                return self._expr(node.body if condition else node.orelse, env)
            return any_of(
                all_of(self._logic(condition), self._logic(self._expr(node.body, env))),
                all_of(negate(self._logic(condition)), self._logic(self._expr(node.orelse, env))),
            )
        if isinstance(node, (ast.List, ast.Tuple, ast.Set)):
            values = [self._expr(value, env) for value in node.elts]
            return tuple(values) if isinstance(node, ast.Tuple) else values if isinstance(node, ast.List) else set(values)
        if isinstance(node, ast.Subscript):
            return self._expr(node.value, env)[self._expr(node.slice, env)]
        raise ValueError(f"Unsupported rule expression: {type(node).__name__}: {ast.unparse(node)}")

    def _compare(self, left: Any, operator: ast.cmpop, right: Any) -> Any:
        comparisons = {
            ast.Eq: "equals",
            ast.NotEq: "notEquals",
            ast.Gt: "greaterThan",
            ast.GtE: "greaterThanOrEqual",
            ast.Lt: "lessThan",
            ast.LtE: "lessThanOrEqual",
        }
        if isinstance(left, OptionRef):
            if left.name in self.pool_refs and isinstance(right, (bool, int)):
                return self._pool_option(left.name, randomized=bool(right))
            if isinstance(operator, ast.In):
                return any_of(*(left.expression("equals", value) for value in right))
            if isinstance(operator, ast.NotIn):
                return all_of(*(left.expression("notEquals", value) for value in right))
            comparison = next((name for kind, name in comparisons.items() if isinstance(operator, kind)), None)
            if comparison is None:
                raise ValueError(f"Unsupported option comparison: {type(operator).__name__}")
            return left.expression(comparison, right)
        if isinstance(right, OptionRef):
            reverse = {
                ast.Eq: "equals",
                ast.NotEq: "notEquals",
                ast.Gt: "lessThan",
                ast.GtE: "lessThanOrEqual",
                ast.Lt: "greaterThan",
                ast.LtE: "greaterThanOrEqual",
            }
            comparison = next((name for kind, name in reverse.items() if isinstance(operator, kind)), None)
            if comparison is None:
                raise ValueError(f"Unsupported reverse option comparison: {type(operator).__name__}")
            return right.expression(comparison, left)
        if isinstance(left, LinearCount) and isinstance(operator, ast.GtE) and isinstance(right, int):
            return self._weighted(left.terms, right)
        if isinstance(operator, ast.Eq):
            return left == right
        if isinstance(operator, ast.NotEq):
            return left != right
        if isinstance(operator, ast.In):
            return left in right
        if isinstance(operator, ast.NotIn):
            return left not in right
        if isinstance(operator, ast.Gt):
            return left > right
        if isinstance(operator, ast.GtE):
            return left >= right
        if isinstance(operator, ast.Lt):
            return left < right
        if isinstance(operator, ast.LtE):
            return left <= right
        raise ValueError(f"Unsupported comparison: {type(operator).__name__}")

    @staticmethod
    def _add(left: Any, right: Any) -> Any:
        if isinstance(left, LinearCount) and isinstance(right, LinearCount):
            return left.add(right)
        if left == 0 and isinstance(right, LinearCount):
            return right
        if right == 0 and isinstance(left, LinearCount):
            return left
        return left + right

    def _logic(self, value: Any) -> dict[str, Any]:
        if isinstance(value, dict) and "type" in value:
            return value
        if isinstance(value, OptionRef):
            if value.name in self.pool_refs:
                return self._pool_option(value.name)
            return value.expression("notEquals", 0)
        return TRUE if bool(value) else FALSE

    def _item(self, name: str, minimum: int | OptionRef = 1) -> dict[str, Any]:
        if isinstance(minimum, OptionRef):
            if minimum.kind != "number":
                raise ValueError(f"Item count uses non-numeric option '{minimum.name}'")
            return self._configured_item(name, {"type": "option", "optionId": minimum.name})
        return {"type": "item", "itemId": self.ids.item(name), "minimum": minimum}

    def _option(self, name: str, value: Any) -> dict[str, Any]:
        if name in self.pool_refs:
            if not isinstance(value, bool):
                raise ValueError(f"Pool option '{name}' was compared to non-boolean value {value!r}")
            return self._pool_option(name, randomized=value)
        ref = next(ref for ref in self.option_refs.values() if ref.name == name)
        return ref.expression("equals", value)

    def _pool_option(
        self,
        name: str,
        entity_ids: list[str] | None = None,
        randomized: bool = True,
    ) -> dict[str, Any]:
        entity_kind, configured_ids, match = self.pool_refs[name]
        expression = {
            "type": "poolState",
            "entityKind": entity_kind,
            "entityIds": entity_ids or configured_ids,
            "match": match,
        }
        return expression if randomized else negate(expression)

    def _configured_item(self, name: str, minimum: dict[str, Any]) -> dict[str, Any]:
        return configured_item(self.ids.item(name), minimum)

    def _configured_notes(self, silo: str) -> dict[str, Any]:
        cost = {
            "type": "fact",
            "factId": Ids.clean("BT_FACT_SILO_COST", silo),
        }
        groups = (
            [{"itemIds": [self.ids.item("Treble Clef")], "mode": "totalCopies", "enabledWhen": TRUE}] * 20
            + [{"itemIds": [self.ids.item("Bass Clef")], "mode": "totalCopies", "enabledWhen": TRUE}] * 10
            + [{"itemIds": [self.ids.item("5 Notes")], "mode": "totalCopies", "enabledWhen": TRUE}] * 5
        )
        return {"type": "configuredItemGroup", "groups": groups, "minimum": cost}

    def _weighted(self, weighted: dict[str, int], minimum: int) -> dict[str, Any]:
        names = sorted(weighted)
        alternatives: list[dict[str, Any]] = []

        def visit(index: int, remaining: int, requirements: list[dict[str, Any]]) -> None:
            if remaining <= 0:
                alternatives.append(all_of(*requirements))
                return
            if index >= len(names):
                return
            name = names[index]
            weight = weighted[name]
            maximum = min(self.item_limits.get(name, 0), (remaining + weight - 1) // weight)
            for count in range(maximum + 1):
                next_requirements = list(requirements)
                if count:
                    next_requirements.append(self._item(name, count))
                visit(index + 1, remaining - count * weight, next_requirements)

        visit(0, minimum, [])
        return any_of(*alternatives)


ARCHIPELAGO_OPTION_IDS = [
    "logic_type", "victory_condition", "open_hag1", "minigame_hunt_length",
    "boss_hunt_length", "jinjo_family_rescue_length", "tokens_in_pool",
    "token_hunt_length", "world_requirements", "randomize_bt_moves",
    "jamjars_silo_costs", "randomize_bk_moves", "egg_behaviour",
    "progressive_beak_buster", "progressive_shoes", "progressive_water_training",
    "progressive_flight", "progressive_egg_aiming", "progressive_bash_attack",
    "randomize_notes", "randomize_treble", "extra_trebleclefs_count",
    "bass_clef_amount", "randomize_jinjos", "randomize_doubloons",
    "randomize_cheato", "cheato_rewards", "randomize_honeycombs",
    "honeyb_rewards", "randomize_tickets", "randomize_green_relics",
    "green_relics_chamber_requirement", "green_relics_boss_requirement",
    "randomize_beans", "randomize_glowbos", "randomize_stop_n_swap",
    "randomize_dino_roar", "nestsanity", "randomize_signposts",
    "randomize_stations", "randomize_chuffy", "randomize_warp_pads",
    "randomize_silos", "open_silos", "skip_puzzles", "randomize_worlds",
    "randomize_world_entrance_loading_zones", "randomize_boss_loading_zones",
    "backdoors", "open_gi_frontdoor", "skip_klungo", "jingaling_jiggy",
]

# Only expose settings which participate in tracker logic or item transforms.
# Whether a check or entrance is randomized is session state owned by the Item
# Pool Options form; it must never be inferred from one of these options.
TRACKER_OPTION_IDS = [
    "logic_type", "victory_condition", "open_hag1", "minigame_hunt_length",
    "boss_hunt_length", "jinjo_family_rescue_length", "token_hunt_length",
    "randomize_bk_moves",
    "egg_behaviour", "progressive_beak_buster", "progressive_shoes",
    "progressive_water_training", "progressive_flight", "progressive_egg_aiming",
    "progressive_bash_attack",
    "green_relics_chamber_requirement", "green_relics_boss_requirement",
    "backdoors", "open_gi_frontdoor", "skip_klungo",
]

def load_world(archipelago: Path, apworld: Path, options: dict[str, Any]) -> Any:
    sys.path.insert(0, str(archipelago))
    # Scope Archipelago's world setup helper to the requested archive.
    import unittest
    os.environ["AP_TEST_WORLDS"] = "generic"
    import worlds
    worlds.__path__.insert(0, str(apworld))
    from worlds.banjo_tooie import BanjoTooieWorld
    from test.general import setup_multiworld

    multiworld = setup_multiworld(
        BanjoTooieWorld,
        steps=("generate_early", "create_regions", "create_items", "set_rules"),
        seed=0,
        options=options,
    )
    return multiworld.worlds[1]




def world_cost_expression(level: int) -> dict[str, Any]:
    return {"type": "fact", "factId": f"BT_FACT_WORLD_{level}_COST"}


def option_ref_for(name: str, value: Any) -> OptionRef:
    option_type = type(value)
    raw_options = getattr(option_type, "options", {})
    if raw_options and set(raw_options) == {"false", "true"}:
        return OptionRef(name, "boolean")
    if hasattr(option_type, "range_start"):
        return OptionRef(name, "number")
    canonical = getattr(option_type, "name_lookup", {})
    names = tuple(sorted((int(number), key) for number, key in canonical.items()))
    return OptionRef(name, "choice", names)


def tracker_option_definition(name: str, option: Any, order: int) -> dict[str, Any]:
    option_type = type(option)
    ref = option_ref_for(name, option)
    description = " ".join(textwrap.dedent(option_type.__doc__ or "").split()) or None
    category = (
        "Victory" if name in {"victory_condition", "open_hag1", "minigame_hunt_length", "boss_hunt_length", "jinjo_family_rescue_length", "tokens_in_pool", "token_hunt_length"}
        else "World Progression" if name in {"world_requirements", "randomize_worlds", "jamjars_silo_costs"}
        else "Item Behavior" if name in {"progressive_beak_buster", "progressive_shoes", "progressive_water_training", "progressive_flight", "progressive_egg_aiming", "progressive_bash_attack", "egg_behaviour"}
        else "Logic"
    )
    common = {
        "id": name,
        "name": getattr(option_type, "display_name", name.replace("_", " ").title()),
        "description": description,
        "category": category,
        "order": order,
        "activeWhen": TRUE,
    }
    if ref.kind == "boolean":
        return {"type": "boolean", **common, "default": bool(option_type.default)}
    if ref.kind == "number":
        return {
            "type": "number", **common, "default": int(option_type.default),
            "minimum": int(option_type.range_start), "maximum": int(option_type.range_end),
        }
    choices = [
        {"value": key, "name": key.replace("_", " ").title(), "activeWhen": TRUE}
        for _, key in ref.value_names
    ]
    return {
        "type": "choice", **common,
        "default": dict(ref.value_names)[int(option_type.default)],
        "choices": choices,
    }


def build_pack(archipelago: Path, apworld: Path) -> dict[str, Any]:
    # Build one structural superset. Options which add checks/regions are enabled;
    # procedural order and loading-zone randomization remain off so no seed-0
    # permutation is accidentally baked into the pack.
    base = load_world(archipelago, apworld, {
        "victory_condition": 4,
        "honeyb_rewards": 1,
        "skip_puzzles": 1,
        "nestsanity": 1,
        "randomize_signposts": 1,
        "randomize_silos": 1,
        "randomize_warp_pads": 1,
        "randomize_tickets": 1,
        "randomize_green_relics": 1,
        "randomize_beans": 1,
        "randomize_worlds": 0,
        "randomize_world_entrance_loading_zones": 0,
        "randomize_boss_loading_zones": 0,
    })
    import importlib
    package = base.__class__.__module__
    regions_module = importlib.import_module(f"{package}.Regions")
    locations_module = importlib.import_module(f"{package}.Locations")
    items_module = importlib.import_module(f"{package}.Items")
    rules_module = importlib.import_module(f"{package}.Rules")
    region_names = importlib.import_module(f"{package}.Names.regionName")
    ids = Ids()

    item_names = sorted(set(base.item_name_to_id) | set(items_module.all_item_table) | {"Kick Around"})
    ids.item_ids = {name: Ids.clean("BT_ITEM", name) for name in item_names}
    all_regions = {region.name for region in base.multiworld.get_regions(1)}
    ids.region_ids = {name: Ids.clean("BT_AREA", name) for name in sorted(all_regions)}
    all_locations = {location.name for location in base.multiworld.get_locations(1)}
    ids.location_ids = {name: Ids.clean("BT_LOCATION", name) for name in sorted(all_locations)}

    item_limits: dict[str, int] = {}
    for item in base.multiworld.get_items():
        item_limits[item.name] = item_limits.get(item.name, 0) + 1

    option_refs = {
        id(getattr(base.options, name)): option_ref_for(name, getattr(base.options, name))
        for name in ARCHIPELAGO_OPTION_IDS
    }
    world_unlocks = {
        "mt_jiggy": ("Mayahem Temple", 1),
        "gm_jiggy": ("Glitter Gulch Mine", 2),
        "ww_jiggy": ("Witchyworld", 3),
        "jrl_jiggy": ("Jolly Roger's Lagoon", 4),
        "tdl_jiggy": ("Terrydactyland", 5),
        "gi_jiggy": ("Grunty Industries", 6),
        "hfp_jiggy": ("Hailfire Peaks", 7),
        "ccl_jiggy": ("Cloud Cuckooland", 8),
        "ck_jiggy": ("Cauldron Keep", 9),
    }
    note_costs = dict(base.jamjars_siloname_costs)
    def table_names(module: Any, name: str) -> set[str]:
        table = getattr(module, name)
        return set(table.keys())

    def mapped_location_names(name: str) -> set[str]:
        return {
            location
            for locations in getattr(regions_module, name).values()
            for location in locations
        }

    conditional_locations = {
        "game_tokens": table_names(locations_module, "MumboTokenGames_table"),
        "boss_tokens": table_names(locations_module, "MumboTokenBoss_table"),
        "jinjo_tokens": table_names(locations_module, "MumboTokenJinjo_table"),
        "cheato_rewards": table_names(locations_module, "CheatoRewardsLoc_table"),
        "honeyb_rewards": table_names(locations_module, "HoneyBRewardsLoc_table"),
        "world_unlocks": {f"World {number} Unlocked" for number in range(1, 10)},
        "nestsanity": mapped_location_names("NEST_REGIONS"),
        "randomize_signposts": mapped_location_names("SIGNPOST_REGIONS"),
        "randomize_silos": mapped_location_names("SILO_REGIONS"),
        "randomize_warp_pads": mapped_location_names("WARP_PAD_REGIONS"),
        "randomize_tickets": mapped_location_names("BTTICKETS_REGIONS"),
        "randomize_green_relics": mapped_location_names("GREEN_RELIC_REGIONS"),
        "randomize_beans": mapped_location_names("BEANS_REGIONS"),
    }
    token_goals = {
        "game_tokens": ("minigame_hunt", "wonderwing_challenge"),
        "boss_tokens": ("boss_hunt", "wonderwing_challenge", "boss_hunt_and_hag1"),
        "jinjo_tokens": ("jinjo_family_rescue", "wonderwing_challenge"),
    }
    goals_by_location = {
        name: goals
        for group, goals in token_goals.items()
        for name in conditional_locations[group]
    }

    # These tags are metadata for the game adapter's slot-data importer. They
    # describe which AP pool switch owns a location; they are never used by the
    # compiler to activate or deactivate the location. The tracker pool editor
    # remains the only source of live pool state.
    pool_option_by_group = {
        "Cheato Page": "randomize_cheato",
        "Jinjo": "randomize_jinjos",
        "Stop 'n' Swop": "randomize_stop_n_swap",
        "Nest": "nestsanity",
        "Treble Clef": "randomize_treble",
        "Signpost": "randomize_signposts",
        "Silos": "randomize_silos",
        "Glowbo": "randomize_glowbos",
        "Honeycomb": "randomize_honeycombs",
        "Jamjars Silo": "randomize_bt_moves",
        "Note": "randomize_notes",
        "Warp Pads": "randomize_warp_pads",
        "Green Relic": "randomize_green_relics",
        "Chuffy": "randomize_chuffy",
        "Train Switch": "randomize_stations",
        "Ticket": "randomize_tickets",
        "Doubloon": "randomize_doubloons",
    }
    def item_default_location(data: Any) -> str:
        return getattr(data, "location", "") or getattr(data, "default_location", "")

    pool_option_by_location: dict[str, str] = {}
    for location_name, data in locations_module.all_location_table.items():
        if getattr(data, "group", "") in pool_option_by_group:
            pool_option_by_location[location_name] = pool_option_by_group[data.group]
    for option_id, table_name in (
        ("cheato_rewards", "CheatoRewardsLoc_table"),
        ("honeyb_rewards", "HoneyBRewardsLoc_table"),
    ):
        for location_name in table_names(locations_module, table_name):
            pool_option_by_location[location_name] = option_id
    for option_id, table_name in (
        ("randomize_beans", "BEANS_REGIONS"),
    ):
        pool_option_by_location.update({name: option_id for name in mapped_location_names(table_name)})
    for option_id, table_name in (
        ("randomize_worlds", "WorldUnlocks_table"),
    ):
        pool_option_by_location.update({name: option_id for name in table_names(locations_module, table_name)})
    for option_id, table_name in (
        ("randomize_bt_moves", "moves_table"),
        ("randomize_dino_roar", "dino_table"),
    ):
        for data in getattr(items_module, table_name).values():
            location = item_default_location(data)
            if location:
                pool_option_by_location[location] = option_id

    def location_enabled(_name: str) -> dict[str, Any]:
        # The exporter deliberately emits a structural superset. The tracker
        # Item Pool Options form decides which checks are randomized, vanilla,
        # manual, or junk after the pack has loaded.
        return TRUE

    world_unlock_items = set(items_module.world_unlock_table)
    victory_item = "Kick Around"
    original_items_by_location = {
        item_default_location(data): name
        for name, data in items_module.all_item_table.items()
        if item_default_location(data)
    }
    original_items_by_location.update({
        f"World {level} Unlocked": item
        for level, item in enumerate(
            ["Mayahem Temple", "Glitter Gulch Mine", "Witchyworld", "Jolly Roger's Lagoon",
             "Terrydactyland", "Grunty Industries", "Hailfire Peaks", "Cloud Cuckooland", "Cauldron Keep"],
            start=1,
        )
    })
    generic_original_items = {
        "Jiggy": "Jiggy",
        "Honeycomb": "Empty Honeycomb",
        "Cheato Page": "Cheato Page",
        "Treble Clef": "Treble Clef",
        "Note": "5 Notes",
        "Doubloon": "Doubloon",
        "Glowbo": "Glowbo",
    }
    for location_name, data in locations_module.all_location_table.items():
        group = getattr(data, "group", "")
        if location_name not in original_items_by_location and group in generic_original_items:
            original_items_by_location[location_name] = generic_original_items[group]

    item_definitions = []
    for name in item_names:
        network_id = base.item_name_to_id.get(name)
        if name in world_unlock_items:
            tags = ["banjo-tooie", "world-unlock"]
            enabled_when = TRUE
        elif name == victory_item:
            tags = ["banjo-tooie", "victory"]
            enabled_when = TRUE
        else:
            tags = ["banjo-tooie", "item"]
            if name == "Mumbo Token":
                tags.append("mumbo-token")
            enabled_when = TRUE
        item_definitions.append({
            "id": ids.item(name),
            "name": name,
            "tags": tags,
            "networkIds": [] if network_id is None else [str(network_id)],
            "enabledWhen": enabled_when,
        })

    world_entries = {
        region_names.MT: region_names.MTE,
        region_names.GM: region_names.GGME,
        region_names.WW: region_names.WWE,
        region_names.JR: region_names.JRLE,
        region_names.TL: region_names.TDLE,
        region_names.GIO: region_names.GIE,
        region_names.HP: region_names.HFPE,
        region_names.CC: region_names.CCLE,
        region_names.CK: region_names.CKE,
    }
    boss_entries = {
        region_names.MTBOSS: region_names.MTTT,
        region_names.GMBOSS: region_names.CHUFFY,
        region_names.WWBOSS: region_names.WW,
        region_names.JRBOSS: region_names.JRLC,
        region_names.TLBOSS: region_names.TLTOP,
        region_names.GIBOSS: region_names.GI1,
        region_names.HPFBOSS: region_names.HP,
        region_names.HPIBOSS: region_names.HP,
        region_names.CCBOSS: region_names.CC,
    }
    skipped_dynamic_edges = (
        {(foyer, world) for world, foyer in world_entries.items()}
        | {(world, foyer) for world, foyer in world_entries.items()}
        | {(source, boss) for boss, source in boss_entries.items()}
        | {(boss, source) for boss, source in boss_entries.items()}
    )

    pool_location_ids = {
        option_id: [ids.location(name) for name in sorted({
            name for name, mapped_option in pool_option_by_location.items()
            if mapped_option == option_id
        })]
        for option_id in set(pool_option_by_location.values())
    }
    pool_refs = {
        option_id: ("location", entity_ids, "all")
        for option_id, entity_ids in pool_location_ids.items()
    }
    pool_refs["randomize_world_entrance_loading_zones"] = (
        "entrance",
        [
            Ids.clean("BT_ENTRANCE", f"{foyer}_world_loading_zone_{world}")
            for world, foyer in world_entries.items()
        ] + [
            Ids.clean("BT_ENTRANCE", f"{world}_world_exit_{foyer}")
            for world, foyer in world_entries.items()
        ],
        "all",
    )
    pool_refs["randomize_boss_loading_zones"] = (
        "entrance",
        [
            Ids.clean("BT_ENTRANCE", f"{boss}_boss_loading_zone_{boss}")
            for boss in boss_entries
        ],
        "all",
    )
    exporter = AstRuleExporter(
        ids,
        item_limits,
        option_refs,
        world_unlocks,
        world_cost_expression,
        pool_refs,
    )

    areas = []
    region_by_name = {region.name: region for region in base.multiworld.get_regions(1)}
    for region_name in sorted(all_regions):
        region = region_by_name.get(region_name)
        locations = []
        events = [{"id": ids.region_event(region_name), "requirement": TRUE, "enabledWhen": TRUE}]
        entrances = []
        if region is not None:
            for location in sorted(region.locations, key=lambda value: value.name):
                requirement = exporter.export(location.access_rule)
                if location.name in conditional_locations["cheato_rewards"]:
                    # Cheato reward locations always exist in Archipelago. When
                    # rewards are disabled they are prefilled and have no
                    # reward-specific access rule; when enabled, the generated
                    # reward rule applies.
                    requirement = any_of(
                        exporter._pool_option("cheato_rewards", randomized=False),
                        all_of(
                            exporter._pool_option("cheato_rewards"),
                            requirement,
                        ),
                    )
                network_id = base.location_name_to_id.get(location.name)
                # AP locked items can include generated seed-0 assignments. Only
                # deterministic vanilla metadata belongs in OriginalItemId.
                original_item = original_items_by_location.get(location.name)
                if location.name == "Hag 1 Defeated":
                    original_item = victory_item
                valid_types = (
                    ["world-unlock"] if location.name in conditional_locations["world_unlocks"]
                    else ["mumbo-token"] if location.name in (
                        conditional_locations["game_tokens"]
                        | conditional_locations["boss_tokens"]
                        | conditional_locations["jinjo_tokens"]
                    )
                    else ["victory"] if location.name == "Hag 1 Defeated"
                    else ["item"]
                )
                enabled_when = location_enabled(location.name)
                tags = ["banjo-tooie", location.__class__.__name__]
                pool_option = pool_option_by_location.get(location.name)
                if pool_option is not None:
                    tags.append(f"pool-option:{pool_option}")
                tags.extend(f"pool-goal:{goal}" for goal in goals_by_location.get(location.name, ()))
                locations.append({
                    "id": ids.location(location.name),
                    "name": location.name,
                    "displayArea": region_name,
                    "kind": "item",
                    "validItemTypes": valid_types,
                    "requirement": requirement,
                    "enabledWhen": enabled_when,
                    "originalItemId": ids.item(original_item) if original_item in ids.item_ids else None,
                    "tags": tags,
                    "networkIds": [] if network_id is None else [str(network_id)],
                })
                events.append({
                    "id": ids.location_event(location.name),
                    "requirement": requirement,
                    "enabledWhen": TRUE,
                })
            ordered_exits = sorted(
                (value for value in region.exits if value.connected_region is not None),
                key=lambda value: (value.name, value.connected_region.name),
            )
            for entrance in ordered_exits:
                if entrance.connected_region is None:
                    continue
                target_name = entrance.connected_region.name
                if (region_name, target_name) in skipped_dynamic_edges:
                    continue
                entrance_id = Ids.clean(
                    "BT_ENTRANCE",
                    f"{region_name}_{entrance.name}_{target_name}",
                )
                entrances.append({
                    "id": entrance_id,
                    "name": entrance.name,
                    "displayArea": region_name,
                    "reverseEntranceId": None,
                    "targetAreaId": ids.region(target_name),
                    "requirement": exporter.export(entrance.access_rule),
                    "enabledWhen": TRUE,
                    "stateEffects": [],
                    "tags": ["banjo-tooie", "entrance"],
                })
        areas.append({
            "id": ids.region(region_name),
            "name": region_name,
            "isStart": region_name == "Menu",
            "enabledWhen": TRUE,
            "initialStates": [],
            "locations": locations,
            "events": events,
            "entrances": entrances,
            "stateTransitions": [],
            "stateExpansions": [],
            "tags": ["banjo-tooie", "area"],
        })

    areas_by_name = {area["name"]: area for area in areas}

    rules_owner = rules_module.BanjoTooieRules(base)
    for source_world, foyer in world_entries.items():
        entrance_id = Ids.clean("BT_ENTRANCE", f"{foyer}_world_loading_zone_{source_world}")
        return_id = Ids.clean("BT_ENTRANCE", f"{source_world}_world_exit_{foyer}")
        areas_by_name[foyer]["entrances"].append({
            "id": entrance_id,
            "name": f"World entrance -> {source_world}",
            "displayArea": foyer,
            "reverseEntranceId": return_id,
            "targetAreaId": ids.region(source_world),
            "requirement": TRUE,
            "enabledWhen": TRUE,
            "canShuffle": True,
            "stateEffects": [],
            "tags": ["banjo-tooie", "world-loading-zone",
                     "loading-zone:" + Ids.clean("", source_world).strip("_").lower()],
        })
        areas_by_name[source_world]["entrances"].append({
            "id": return_id,
            "name": f"World exit -> {foyer}",
            "displayArea": source_world,
            "reverseEntranceId": entrance_id,
            "targetAreaId": ids.region(foyer),
            "requirement": exporter._call(rules_owner.GGM_to_PL, ()) if source_world == region_names.GM else TRUE,
            "enabledWhen": TRUE,
            "canShuffle": True,
            "stateEffects": [],
            "tags": ["banjo-tooie", "world-loading-zone", "return"],
        })

    boss_source_rules = {
        region_names.MTBOSS: exporter._configured_item(
            "Green Relic", {"type": "option", "optionId": "green_relics_boss_requirement"}),
        region_names.GMBOSS: TRUE,
        region_names.WWBOSS: TRUE,
        region_names.JRBOSS: any_of(
            all_of(any_of(exporter._call(rules_owner.grenade_eggs_item, ()), exporter._call(rules_owner.clockwork_eggs_item, ())),
                   exporter._call(rules_owner.sub_aqua_egg_aiming, ())),
            exporter._call(rules_owner.humbaJRL, ()),
            exporter._call(rules_owner.talon_torpedo, ()),
        ),
        region_names.TLBOSS: TRUE,
        region_names.GIBOSS: exporter._call(rules_owner.can_enter_gi_repair_depot, ()),
        region_names.HPFBOSS: exporter._call(rules_owner.flight_pad, ()),
        region_names.HPIBOSS: exporter._call(rules_owner.can_reach_hfp_ice_crater, ()),
        region_names.CCBOSS: TRUE,
    }
    boss_destination_rules = {
        region_names.MTBOSS: exporter._call(rules_owner.breegull_blaster, ()),
        region_names.GMBOSS: TRUE,
        region_names.WWBOSS: exporter._call(rules_owner.can_enter_big_top, ()),
        region_names.JRBOSS: all_of(
            exporter._call(rules_owner.sub_aqua_egg_aiming, ()),
            exporter._call(rules_owner.grenade_eggs_item, ()),
        ),
        region_names.TLBOSS: TRUE,
        region_names.GIBOSS: exporter._call(rules_owner.grenade_eggs_item, ()),
        region_names.HPFBOSS: exporter._call(rules_owner.ice_eggs_item, ()),
        region_names.HPIBOSS: TRUE,
        region_names.CCBOSS: TRUE,
    }
    def receiving_area(name: str, target: str, requirement: dict[str, Any]) -> str:
        if requirement == TRUE:
            return ids.region(target)
        area_id = Ids.clean("BT_AREA", name)
        areas.append({
            "id": area_id, "name": name, "enabledWhen": TRUE,
            "locations": [], "events": [],
            "entrances": [{
                "id": Ids.clean("BT_ENTRANCE", f"{name}_to_{target}"),
                "name": f"Enter {target}", "targetAreaId": ids.region(target),
                "requirement": requirement, "enabledWhen": TRUE,
            }],
        })
        return area_id

    boss_return_rules = {
        region_names.MTBOSS: exporter._call(rules_owner.breegull_blaster, ()),
        region_names.GMBOSS: exporter._call(rules_owner.train_raised, ()),
    }
    for source_boss, source_area in boss_entries.items():
        entrance_id = Ids.clean("BT_ENTRANCE", f"{source_boss}_boss_loading_zone_{source_boss}")
        return_id = Ids.clean("BT_ENTRANCE", f"{source_boss}_boss_exit_{source_area}")
        # Requirements on the receiving side travel with the destination, not
        # with the source entrance. Ordinary areas/edges express both sides.
        destination_area = receiving_area(f"{source_boss} Entry", source_boss, boss_destination_rules[source_boss])
        return_area = receiving_area(f"{source_boss} Exit", source_area, boss_return_rules.get(source_boss, TRUE))
        areas_by_name[source_area]["entrances"].append({
            "id": entrance_id,
            "name": f"Boss entrance -> {source_boss}",
            "displayArea": source_area,
            "reverseEntranceId": return_id,
            "targetAreaId": destination_area,
            "requirement": boss_source_rules[source_boss],
            "enabledWhen": TRUE,
            "canShuffle": True,
            "stateEffects": [],
            "tags": ["banjo-tooie", "boss-loading-zone",
                     "loading-zone:" + Ids.clean("", source_boss).strip("_").lower()],
        })
        areas_by_name[source_boss]["entrances"].append({
            "id": return_id,
            "name": f"Boss exit -> {source_area}",
            "displayArea": source_boss,
            "reverseEntranceId": entrance_id,
            "targetAreaId": return_area,
            "requirement": TRUE,
            "enabledWhen": TRUE,
            "canShuffle": True,
            "stateEffects": [],
            "tags": ["banjo-tooie", "boss-loading-zone", "return"],
        })

    transform_rules: list[dict[str, Any]] = []
    progressive_aliases = [
        ("Progressive Beak Buster", option_expression("progressive_beak_buster", True, "boolean")),
        ("Progressive Eggs", option_expression("egg_behaviour", "progressive_eggs")),
        ("Progressive Shoes", option_expression("progressive_shoes", True, "boolean")),
        ("Progressive Water Training", option_expression("progressive_water_training", "basic")),
        ("Progressive Advanced Water Training", option_expression("progressive_water_training", "advanced")),
        ("Progressive Bash Attack", option_expression("progressive_bash_attack", True, "boolean")),
        ("Progressive Flight", option_expression("progressive_flight", True, "boolean")),
        ("Progressive Egg Aim", option_expression("progressive_egg_aiming", "basic")),
        ("Progressive Advanced Egg Aim", option_expression("progressive_egg_aiming", "advanced")),
    ]
    for target, when in progressive_aliases:
        for source in items_module.progressive_ability_breakdown.get(target, []):
            transform_rules.append({
                "type": "itemAlias",
                "id": Ids.clean("BT_ALIAS", f"{source}_to_{target}"),
                "when": when,
                "fromItemId": ids.item(source),
                "toItemId": ids.item(target),
            })

    silo_items = sorted(items_module.silo_table)

    def default_option_bool(option_id: str) -> bool:
        option = getattr(base.options, option_id)
        default = getattr(type(option), "default", option.value)
        return bool(default)

    default_location_pool_modes = {ids.location("Hag 1 Defeated"): "unrandomized"}
    for location_name, option_id in pool_option_by_location.items():
        if default_option_bool(option_id):
            continue
        location_id = ids.location(location_name)
        default_location_pool_modes[location_id] = (
            "unrandomized"
            if original_items_by_location.get(location_name) in ids.item_ids
            else "forcedJunk"
        )

    victory_option = type(base.options.victory_condition)
    default_goal = victory_option.name_lookup[victory_option.default]
    for group, goals in token_goals.items():
        if default_goal not in goals:
            for location_name in sorted(conditional_locations[group]):
                default_location_pool_modes[ids.location(location_name)] = "forcedJunk"

    import zipfile
    with zipfile.ZipFile(apworld) as archive:
        manifest = json.loads(archive.read("banjo_tooie/archipelago.json"))

    pack = {
        "schemaVersion": 1,
        "id": "banjo-tooie-ap",
        "gameId": "banjo-tooie",
        "name": "Banjo-Tooie (Archipelago)",
        "version": manifest.get("world_version", "unknown"),
        "areaOrder": [region.name for region in base.multiworld.get_regions(1)],
        "baseWorld": {"items": item_definitions, "areas": areas},
        "variantGroups": [],
        "overlays": [],
        "stateDimensions": [],
        "options": [tracker_option_definition(name, getattr(base.options, name), order)
                    for order, name in enumerate(TRACKER_OPTION_IDS)],
        "resolvedFactDefinitions": (
            [{
                "id": f"BT_FACT_WORLD_{level}_COST",
                "name": f"World {level} Jiggy Requirement",
                "description": "Jiggies needed to unlock this world slot.",
                "category": "World Progression",
                "order": level,
                "valueKind": "number",
                "default": {"type": "number", "value": [1, 4, 8, 14, 20, 28, 36, 45, 55][level - 1]},
                "minimum": 1,
                "maximum": [1, 10, 20, 30, 50, 60, 70, 80, 90][level - 1],
                "choices": [],
            } for level in range(1, 10)]
            + [{
                "id": Ids.clean("BT_FACT_SILO_COST", silo),
                "name": f"{silo} Note Cost",
                "description": "Notes needed to learn this Jamjars move.",
                "category": "World Progression",
                "order": 20 + index,
                "valueKind": "number",
                "default": {"type": "number", "value": note_costs[silo]},
                "minimum": 0,
                "maximum": 800,
                "choices": [],
            } for index, silo in enumerate(sorted(note_costs))]
        ),
        "optionNormalizationRules": [],
        "objectives": [
            {
                "id": f"victory-{choice}",
                "name": name,
                "requirement": exporter._call(getattr(rules_owner, method), ()),
                "enabledWhen": option_expression("victory_condition", choice),
                "requiredForCompletion": True,
            }
            for choice, name, method in [
                ("hag1", "Defeat HAG 1", "victory_hag1"),
                ("minigame_hunt", "Minigame Hunt", "victory_minigame_hunt"),
                ("boss_hunt", "Boss Hunt", "victory_boss_hunt"),
                ("jinjo_family_rescue", "Jinjo Family Rescue", "victory_jinjo_rescue"),
                ("wonderwing_challenge", "Wonderwing Challenge", "victory_wonderwing"),
                ("token_hunt", "Token Hunt", "victory_token_hunt"),
                ("boss_hunt_and_hag1", "Boss Hunt and HAG 1", "victory_hag1"),
            ]
        ],
        "symbols": {},
        "transformRules": transform_rules,
        "defaultTrackerState": {
            "defaultLocationPoolMode": "randomized",
            "defaultEntrancePoolMode": "unrandomized",
            "locationPoolModes": default_location_pool_modes,
            "startingItems": {ids.item("Blue Eggs"): 1},
        },
    }
    for area in areas:
        for kind in ("locations", "events", "entrances", "stateTransitions"):
            for entry in area.get(kind, []):
                entry["factIds"] = list(dict.fromkeys(linked_fact_ids(
                    [entry["requirement"], entry["enabledWhen"]])))
    return chunk_deep_expressions(pack)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("archipelago", type=Path)
    parser.add_argument("apworld", type=Path)
    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).parents[1] / "Logic Packs" / "BanjoTooie.logicpack.json",
    )
    args = parser.parse_args()
    pack = build_pack(args.archipelago.resolve(), args.apworld.resolve())
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(pack, indent=2) + "\n", encoding="utf-8")
    print(f"Wrote {args.output} ({len(pack['baseWorld']['items'])} items, "
          f"{sum(len(area['locations']) for area in pack['baseWorld']['areas'])} locations, "
          f"{len(pack['baseWorld']['areas'])} areas)")


if __name__ == "__main__":
    main()
