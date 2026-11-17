"""Translate OoTRR's Python-like rules into the existing pack expression language.

Maintainer-only tooling. Neither Python nor the randomizer is used by the tracker.
The source semantics are crates/core/src/{rules,world,search}.rs at v0.6.2.
"""
from __future__ import annotations

import ast
import hashlib
import json
import re
import sys
from dataclasses import dataclass
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / 'MMR Tracker Core' / 'Tools'))
from logic_pack_builder import TRUE, FALSE, all_of, any_of, negate, item, event, option_expression


def load_logic(path):
    # OoTR's JSON dialect permits # comments and literal newlines in strings.
    out, quoted, escaped, comment = [], False, False, False
    for c in Path(path).read_text(encoding='utf-8'):
        if comment:
            if c == '\n':
                comment = False
                out.append(c)
        elif quoted:
            out.append(c)
            if escaped:
                escaped = False
            elif c == '\\':
                escaped = True
            elif c == '"':
                quoted = False
        elif c == '#':
            comment = True
        else:
            out.append(c)
            if c == '"':
                quoted = True
    return json.loads(''.join(out), strict=False)


def escape(name):
    return re.sub(r"['()\[\]-]", '', name.replace(' ', '_'))


def node(text):
    return ast.parse(' '.join(text.split()), mode='eval').body


@dataclass(frozen=True)
class Variable:
    id: str


@dataclass(frozen=True)
class Quantity:
    ids: tuple[str, ...]
    distinct: bool = False


@dataclass
class Conditional:
    when: dict
    yes: object
    no: object


class Rules:
    def __init__(self, source, items, regions):
        self.source = Path(source)
        self.items = {escape(x['name']): x['name'] for x in items}
        self.defaults = load_logic(self.source / 'data/logic/settings.json')
        shims = load_logic(self.source / 'data/logic/shims.json')
        self.groups = shims['groups']
        self.macros = {}
        # Aliases loaded later override shims, just as Aliases::load does.
        for helpers in [shims['helpers'], load_logic(self.source / 'data/logic/LogicHelpers.json')]:
            for signature, body in helpers.items():
                name, _, args = signature.partition('(')
                self.macros[name] = ([x.strip() for x in args.rstrip(')').split(',') if x.strip()], node(body))
        self.regions = regions
        self.events = {escape(k): k for r in regions.values() for k in r.get('events', {})}
        self.symbols = {}
        self.subrules = {}
        self.used_options = set()
        self.option_values = {}
        self.stack = set()
        self.macro_results = {}

    def symbol(self, expression):
        if expression in (TRUE, FALSE) or expression['type'] in ('item', 'event', 'state', 'option'):
            return expression
        key = 'ootrr:expr:' + hashlib.sha256(json.dumps(expression, sort_keys=True).encode()).hexdigest()[:24]
        self.symbols.setdefault(key, expression)
        return {'type': 'symbol', 'symbolId': key}

    def option(self, name, value, comparison='equals'):
        self.used_options.add(name)
        if not isinstance(value, (list, dict)):
            self.option_values.setdefault(name, set()).add(value)
        kind = 'boolean' if isinstance(value, bool) else 'number' if isinstance(value, (int, float)) else 'choice'
        return {**option_expression(name, value, kind), 'comparison': comparison}

    def state(self, age):
        return {'type': 'state', 'dimensionId': 'age', 'values': [age]}

    def truth(self, v):
        if isinstance(v, dict):
            return v
        if isinstance(v, Variable):
            d = self.defaults[v.id]
            if isinstance(d, bool):
                return self.option(v.id, True)
            if isinstance(d, (int, float)):
                return negate(self.option(v.id, 0))
            if isinstance(d, str):
                return negate(self.option(v.id, ''))
            raise ValueError(f'Non-scalar truth test: {v.id}')
        if isinstance(v, Quantity):
            return self.count(v, 1)
        if isinstance(v, Conditional):
            return any_of(all_of(v.when, self.truth(v.yes)), all_of(negate(v.when), self.truth(v.no)))
        return TRUE if v else FALSE

    def integer(self, v):
        if isinstance(v, Variable):
            self.used_options.add(v.id)
            return {'type': 'option', 'optionId': v.id}
        if isinstance(v, Conditional):
            return {'type': 'conditional', 'when': v.when, 'then': self.integer(v.yes), 'otherwise': self.integer(v.no)}
        if isinstance(v, dict) and v.get('type') in ('add', 'constant'):
            return v
        if not isinstance(v, (int, float)) or int(v) != v:
            raise ValueError(f'Not an integer: {v!r}')
        return {'type': 'constant', 'value': int(v)}

    def count(self, quantity, minimum):
        if isinstance(minimum, (int, float)) and minimum <= 0:
            return TRUE
        ids = list(dict.fromkeys(quantity.ids))
        if len(ids) == 1 and not quantity.distinct:
            if isinstance(minimum, (int, float)):
                return item(ids[0], int(minimum))
            return {'type': 'configuredItem', 'itemId': ids[0], 'minimum': self.integer(minimum)}
        if isinstance(minimum, (int, float)):
            return {'type': 'itemGroup', 'itemIds': ids, 'mode': 'distinctItems' if quantity.distinct else 'totalCopies', 'minimum': int(minimum)}
        return {'type': 'configuredItemGroup', 'groups': [{'itemIds': ids, 'mode': 'distinctItems' if quantity.distinct else 'totalCopies'}], 'minimum': self.integer(minimum)}

    def item_name(self, n):
        if isinstance(n, ast.Constant) and isinstance(n.value, str):
            return self.items.get(escape(n.value), self.events.get(escape(n.value), n.value))
        if isinstance(n, ast.Name):
            return self.items.get(n.id, self.events.get(n.id, n.id.replace('_', ' ')))
        raise ValueError(f'Expected item identity: {ast.dump(n)}')

    def has(self, n, minimum=1):
        name = self.item_name(n)
        # OoTRR stores logical events in the same item table as physical items.
        # Core already has event identities, so accept either actual inventory or
        # the reached milestone when the source identity serves both purposes.
        if escape(name) in self.events and minimum == 1:
            milestone = event(self.events[escape(name)])
            return any_of(milestone, item(self.items[escape(name)])) if escape(name) in self.items else milestone
        if escape(name) in self.items:
            return self.count(Quantity((self.items[escape(name)],)), minimum)
        if minimum != 1:
            raise ValueError(f'Count of event {name}')
        if escape(name) not in self.events:
            raise ValueError(f'Unknown item/event {name}')
        return event(self.events[escape(name)])

    def parse(self, text, region):
        try:
            return self.symbol(self.truth(self.read(node(text), region, {})))
        except Exception as e:
            raise ValueError(f'{region}: {text!r}: {e}') from e

    def macro(self, name, args, region, env):
        params, body = self.macros[name]
        if len(args) != len(params):
            raise ValueError(f'{name} expects {len(params)} arguments')
        bindings = {p: self.substitute(a, env) for p, a in zip(params, args)}
        body = self.substitute(body, bindings)
        key = (region, name, ast.dump(body))
        if key in self.macro_results:
            return self.macro_results[key]
        if key in self.stack:
            raise ValueError(f'Recursive helper {name}')
        self.stack.add(key)
        try:
            result = self.symbol(self.truth(self.read(body, region, {})))
            self.macro_results[key] = result
            return result
        finally:
            self.stack.remove(key)

    @staticmethod
    def substitute(n, env):
        class Replace(ast.NodeTransformer):
            def visit_Name(self, value):
                return env.get(value.id, value)
        # Transformer mutates its input; helpers are shared across all regions.
        import copy
        return Replace().visit(copy.deepcopy(n))

    def read(self, n, region, env, operand=False):
        if isinstance(n, ast.Name) and n.id in env:
            return self.read(env[n.id], region, {}, operand)
        if isinstance(n, ast.Constant):
            if isinstance(n.value, str) and not operand:
                return self.has(n)
            return n.value
        if isinstance(n, ast.Name):
            name = n.id
            if name == 'age':
                return Variable('@age')
            if name in ('at_day', 'at_night', 'at_dampe_time'):
                skip = 'skip_to_day' if name == 'at_day' else 'skip_to_night' if name == 'at_night' else 'skip_to_dampe'
                return any_of(negate(self.option('ensure_tod_access', True)), self.macro(skip, [], region, env),
                              {'type': 'state', 'dimensionId': 'ootTime', 'values': ['day' if name == 'at_day' else 'night']})
            if name in self.macros:
                return self.macro(name, [], region, env)
            if name in self.items and name not in self.defaults:
                return self.items[name] if operand else self.has(n)
            if name in self.defaults:
                return Variable(name)
            if name in self.events:
                return event(self.events[name])
            if operand:
                return name
            raise ValueError(f'Unknown identifier {name}')
        if isinstance(n, ast.BoolOp):
            terms = [self.truth(self.read(v, region, env)) for v in n.values]
            return self.symbol((all_of if isinstance(n.op, ast.And) else any_of)(*terms))
        if isinstance(n, ast.UnaryOp):
            v = self.read(n.operand, region, env, operand)
            return negate(self.truth(v)) if isinstance(n.op, ast.Not) else self.arithmetic(ast.Mult(), -1, v)
        if isinstance(n, ast.IfExp):
            c = self.truth(self.read(n.test, region, env))
            if c == TRUE:
                return self.read(n.body, region, env, operand)
            if c == FALSE:
                return self.read(n.orelse, region, env, operand)
            return Conditional(c, self.read(n.body, region, env, operand), self.read(n.orelse, region, env, operand))
        if isinstance(n, ast.Tuple) and not operand:
            if len(n.elts) != 2:
                raise ValueError('Item/count tuple must contain two entries')
            return self.has(n.elts[0], self.read(n.elts[1], region, env, True))
        if isinstance(n, (ast.Tuple, ast.List)):
            return [self.read(x, region, env, True) for x in n.elts]
        if isinstance(n, ast.BinOp):
            return self.arithmetic(n.op, self.read(n.left, region, env, True), self.read(n.right, region, env, True))
        if isinstance(n, ast.Compare):
            # OoTRR treats two non-setting bare names as literal identities.
            if len(n.ops) == 1 and isinstance(n.ops[0], ast.Eq) and isinstance(n.left, ast.Name) and isinstance(n.comparators[0], ast.Name):
                a, b = n.left.id, n.comparators[0].id
                if a not in self.defaults and b not in self.defaults:
                    return TRUE if a == b else FALSE
            values = [self.read(v, region, env, True) for v in [n.left, *n.comparators]]
            return all_of(*(self.compare(op, a, b) for op, a, b in zip(n.ops, values, values[1:])))
        if isinstance(n, ast.Subscript):
            name = n.value.id
            key = n.slice.id.replace('_', ' ') if isinstance(n.slice, ast.Name) else n.slice.value
            self.defaults.setdefault(name + ':' + key, self.defaults[name][key])
            return Variable(name + ':' + key)
        if isinstance(n, ast.Call) and isinstance(n.func, ast.Name):
            name, args = n.func.id, n.args
            if name in ('here', 'at'):
                target, body = (region, args[0]) if name == 'here' else (args[0].value, args[1])
                body = self.substitute(body, env)
                key = (target, ast.dump(body))
                if key not in self.subrules:
                    eid = 'ootrr:at:' + hashlib.sha256(repr(key).encode()).hexdigest()[:24]
                    self.subrules[key] = eid
                    self.events[escape(eid)] = eid
                    req = self.truth(self.read(body, target, {}))
                    self.regions[target].setdefault('_subevents', []).append({'id': eid, 'requirement': self.symbol(req)})
                return event(self.subrules[key])
            if name in self.macros:
                return self.macro(name, args, region, env)
            if name == 'has':
                return self.has(args[0], self.read(args[1], region, env, True) if len(args) > 1 else 1)
            if name in ('has_any_of', 'has_all_of', 'count_distinct'):
                flat = args[0].elts if len(args) == 1 and isinstance(args[0], (ast.List, ast.Tuple)) else args
                if name == 'count_distinct':
                    return Quantity(tuple(self.item_name(a) for a in flat), True)
                return (any_of if name == 'has_any_of' else all_of)(*(self.has(a) for a in flat))
            if name in ('count', 'item_count'):
                return Quantity((self.item_name(args[0]),))
            if name in ('count_group', 'has_group'):
                key = args[0].id if isinstance(args[0], ast.Name) else args[0].value
                q = Quantity(tuple(self.groups[key]), True)
                return q if name == 'count_group' else self.count(q, self.read(args[1], region, env, True) if len(args) > 1 else 1)
        raise ValueError(f'Unsupported rule: {ast.dump(n)}')

    def arithmetic(self, op, a, b):
        if isinstance(a, Conditional):
            return Conditional(a.when, self.arithmetic(op, a.yes, b), self.arithmetic(op, a.no, b))
        if isinstance(b, Conditional):
            return Conditional(b.when, self.arithmetic(op, a, b.yes), self.arithmetic(op, a, b.no))
        if isinstance(a, (int, float)) and isinstance(b, (int, float)):
            import operator
            return {ast.Add: operator.add, ast.Sub: operator.sub, ast.Mult: operator.mul, ast.Div: operator.truediv, ast.FloorDiv: operator.floordiv, ast.Mod: operator.mod}[type(op)](a, b)
        if isinstance(op, ast.Add):
            return {'type': 'add', 'terms': [self.integer(a), self.integer(b)]}
        if isinstance(op, ast.Sub) and isinstance(b, (int, float)):
            return self.arithmetic(ast.Add(), a, -b)
        if isinstance(op, ast.Mult) and isinstance(b, int) and b >= 0:
            return {'type': 'add', 'terms': [self.integer(a)] * b}
        raise ValueError(f'Unsupported numeric operation: {op!r}, {a!r}, {b!r}')

    def compare(self, op, a, b):
        if isinstance(a, Conditional):
            return any_of(all_of(a.when, self.compare(op, a.yes, b)), all_of(negate(a.when), self.compare(op, a.no, b)))
        if isinstance(b, Conditional):
            return any_of(all_of(b.when, self.compare(op, a, b.yes)), all_of(negate(b.when), self.compare(op, a, b.no)))
        if isinstance(a, Variable) and a.id == '@age':
            if isinstance(b, Variable):
                result = any_of(*(all_of(self.state(age), self.option(b.id, age)) for age in ['child', 'adult']))
            else:
                result = self.state(b)
            return negate(result) if isinstance(op, ast.NotEq) else result
        if isinstance(a, Quantity):
            if isinstance(op, ast.GtE):
                return self.count(a, b)
            if isinstance(op, ast.Gt):
                return self.count(a, self.arithmetic(ast.Add(), b, 1))
            if isinstance(op, (ast.Eq, ast.NotEq)):
                result = all_of(self.count(a, b), negate(self.count(a, self.arithmetic(ast.Add(), b, 1))))
                return negate(result) if isinstance(op, ast.NotEq) else result
            if isinstance(op, ast.Lt):
                return negate(self.count(a, b))
            if isinstance(op, ast.LtE):
                return negate(self.count(a, self.arithmetic(ast.Add(), b, 1)))
        if isinstance(a, Variable):
            comparisons = {ast.Eq: 'equals', ast.NotEq: 'notEquals', ast.GtE: 'greaterThanOrEqual', ast.Gt: 'greaterThan', ast.Lt: 'lessThan', ast.LtE: 'lessThanOrEqual'}
            return self.option(a.id, b, comparisons[type(op)])
        if isinstance(b, Variable) and isinstance(op, (ast.In, ast.NotIn)):
            result = self.option(b.id, a, 'contains')
            return negate(result) if isinstance(op, ast.NotIn) else result
        import operator
        fn = {ast.Eq: operator.eq, ast.NotEq: operator.ne, ast.GtE: operator.ge, ast.Gt: operator.gt, ast.Lt: operator.lt, ast.LtE: operator.le, ast.In: lambda x,y:x in y, ast.NotIn: lambda x,y:x not in y}[type(op)]
        return TRUE if fn(a, b) else FALSE
