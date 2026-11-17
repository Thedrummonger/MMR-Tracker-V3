"""JSON construction helpers for Python pack exporters; no tracker/runtime dependency."""

from __future__ import annotations

import json
from typing import Any, Iterable


TRUE = {"type": "constant", "value": True}
FALSE = {"type": "constant", "value": False}


def all_of(*terms: dict[str, Any]) -> dict[str, Any]:
    flattened: list[dict[str, Any]] = []
    for term in terms:
        if term == FALSE:
            return FALSE
        if term == TRUE:
            continue
        if term.get("type") == "all":
            flattened.extend(term["terms"])
        else:
            flattened.append(term)
    flattened = unique(flattened)
    if not flattened:
        return TRUE
    if len(flattened) == 1:
        return flattened[0]
    return {"type": "all", "terms": flattened}


def any_of(*terms: dict[str, Any]) -> dict[str, Any]:
    flattened: list[dict[str, Any]] = []
    for term in terms:
        if term == TRUE:
            return TRUE
        if term == FALSE:
            continue
        if term.get("type") == "any":
            flattened.extend(term["terms"])
        else:
            flattened.append(term)
    flattened = unique(flattened)
    if not flattened:
        return FALSE
    if len(flattened) == 1:
        return flattened[0]
    return {"type": "any", "terms": flattened}


def negate(term: dict[str, Any]) -> dict[str, Any]:
    if term == TRUE:
        return FALSE
    if term == FALSE:
        return TRUE
    if term.get("type") == "not":
        return term["term"]
    if term.get("type") == "all":
        return any_of(*(negate(value) for value in term["terms"]))
    if term.get("type") == "any":
        return all_of(*(negate(value) for value in term["terms"]))
    if term.get("type") in {"option", "fact"}:
        inverse = {
            "equals": "notEquals",
            "notEquals": "equals",
            "greaterThan": "lessThanOrEqual",
            "greaterThanOrEqual": "lessThan",
            "lessThan": "greaterThanOrEqual",
            "lessThanOrEqual": "greaterThan",
        }.get(term.get("comparison"))
        if inverse is not None:
            return {**term, "comparison": inverse}
    return {"type": "not", "term": term}


def unique(values: Iterable[dict[str, Any]]) -> list[dict[str, Any]]:
    found: set[str] = set()
    result: list[dict[str, Any]] = []
    for value in values:
        key = json.dumps(value, sort_keys=True, separators=(",", ":"))
        if key not in found:
            found.add(key)
            result.append(value)
    return result


def option_expression(option_id: str, value: Any, value_type: str = "choice") -> dict[str, Any]:
    return {
        "type": "option",
        "optionId": option_id,
        "comparison": "equals",
        "value": {"type": value_type, "value": value},
    }


def option_not(option_id: str, value: Any, value_type: str = "choice") -> dict[str, Any]:
    result = option_expression(option_id, value, value_type)
    result["comparison"] = "notEquals"
    return result


def fact_expression(fact_id: str, value: str) -> dict[str, Any]:
    return {
        "type": "fact",
        "factId": fact_id,
        "comparison": "equals",
        "value": {"type": "choice", "value": value},
    }


def fact_boolean(fact_id: str, value: bool = True) -> dict[str, Any]:
    return {
        "type": "fact",
        "factId": fact_id,
        "comparison": "equals",
        "value": {"type": "boolean", "value": value},
    }


def conditional_integer(when: dict[str, Any], then: dict[str, Any], otherwise: dict[str, Any]) -> dict[str, Any]:
    return {"type": "conditional", "when": when, "then": then, "otherwise": otherwise}


def item(item_id: str, minimum: int = 1) -> dict[str, Any]:
    return {"type": "item", "itemId": item_id, "minimum": minimum}


def item_at_location(item_id: str, location_id: str) -> dict[str, Any]:
    return {"type": "locationItem", "locationId": location_id, "itemId": item_id}


def checked_locations(location_ids: Iterable[str], minimum: int | dict[str, Any] = 1) -> dict[str, Any]:
    return {"type": "checkedLocations" if isinstance(minimum, int) else "configuredCheckedLocations",
            "locationIds": list(location_ids), "minimum": minimum}


def entrance_destination(entrance_id: str, destination_id: str) -> dict[str, Any]:
    return {"type": "entranceDestination", "entranceId": entrance_id, "destinationId": destination_id}


def area_at_exit(area_id: str, entrance_id: str) -> dict[str, Any]:
    return {"type": "entranceArea", "entranceId": entrance_id, "areaId": area_id}


def event(event_id: str, required: bool = True) -> dict[str, Any]:
    return {"type": "event", "eventId": event_id, "required": required}


def in_state(reference: dict[str, Any], *dimensions: str, unrandomized_only: bool = False) -> dict[str, Any]:
    return {"type": "stateReference", "reference": reference,
            "unrandomizedDimensions" if unrandomized_only else "dimensions": list(dimensions)}


def configured_item(item_id: str, minimum: dict[str, Any]) -> dict[str, Any]:
    return {"type": "configuredItem", "itemId": item_id, "minimum": minimum}


def state(dimension: str, value: str) -> dict[str, Any]:
    return {"type": "state", "dimensionId": dimension, "comparison": "equals", "values": [value]}


def state_in(dimension: str, values: Iterable[str]) -> dict[str, Any]:
    return {"type": "state", "dimensionId": dimension, "comparison": "in", "values": list(values)}


def expand_forward(dimension: str, continue_requirements: dict[str, Any] | None = None) -> dict[str, Any]:
    return {"dimensionId": dimension, "includedValues": [], "expandForward": True,
            "continueRequirements": continue_requirements if continue_requirements is not None else {}}
