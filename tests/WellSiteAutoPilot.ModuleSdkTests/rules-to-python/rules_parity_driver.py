"""Runs a Python module written from rules for the rules-to-Python parity checks (RulesPythonParityChecks.cs).

Usage: python -I -B rules_parity_driver.py <code-folder> < request.json > response.json

The request names what to describe and what to run; the response describes the written module's shape, the runtime's
record classes and constants, the result of each run and module execution, and each arithmetic case, so the checks can hold
every one to the app. Nothing here judges a result: the checks compare.
"""

from __future__ import annotations

import dataclasses
import sys
from datetime import datetime
from decimal import Decimal


def main() -> int:
    sys.path.insert(0, sys.argv[1])
    import logic_module  # noqa: E402 - the folder is only known at run time
    import wsa_rules  # noqa: E402

    request = wsa_rules.loads(sys.stdin.read())
    response = {
        "sdkVersion": wsa_rules.SDK_VERSION,
        "shape": describe(logic_module.SHAPE, wsa_rules),
        "classes": classes(request["records"], wsa_rules),
        "constants": constants(request["constants"], wsa_rules),
        "runs": [run(item, logic_module.SHAPE, wsa_rules) for item in request["runs"]],
        "executions": [execute(text, logic_module, wsa_rules) for text in request["executions"]],
        "arithmetic": [arithmetic(case, wsa_rules) for case in request["arithmetic"]],
    }
    sys.stdout.write(wsa_rules.dumps(response))
    return 0


def pascal(name: str) -> str:
    return "".join(part[:1].upper() + part[1:] for part in name.split("_"))


def describe(value, wsa_rules):
    """A value as the checks describe the app's: records with their type and every field, formulas by their text."""
    if value is None or isinstance(value, (bool, str, Decimal)):
        return value
    if isinstance(value, int):
        return value
    if isinstance(value, wsa_rules.RuleFormula):
        return {"$formula": value.text}
    if dataclasses.is_dataclass(value):
        described = {"$type": type(value).__name__}
        for field in dataclasses.fields(value):
            described[pascal(field.name)] = describe(getattr(value, field.name), wsa_rules)
        return described
    if isinstance(value, dict):
        return {"$map": [[key, describe(item, wsa_rules)] for key, item in value.items()]}
    if isinstance(value, (list, tuple)):
        return [describe(item, wsa_rules) for item in value]
    raise TypeError(f"Nothing describes a {type(value).__name__}.")


def classes(names, wsa_rules):
    described = {}
    for name in names:
        cls = getattr(wsa_rules, name, None)
        if cls is None or not dataclasses.is_dataclass(cls):
            described[name] = None
            continue
        fields = []
        for field in dataclasses.fields(cls):
            required = field.default is dataclasses.MISSING and field.default_factory is dataclasses.MISSING
            fields.append({"name": field.name, "required": required,
                           "default": None if required else describe(field.default, wsa_rules)})
        described[name] = fields
    return described


def constants(wanted, wsa_rules):
    found = {}
    for item in wanted:
        owner = getattr(wsa_rules, item["type"], None)
        value = getattr(owner, item["name"], None) if owner is not None else None
        found[item["type"] + "." + item["name"]] = value if isinstance(value, (str, int)) and not isinstance(value, bool) else None
    return found


def value_of(encoded, wsa_rules):
    kind = encoded["kind"]
    if kind == "Number":
        return wsa_rules.RuleValue.of_number(wsa_rules.Num(encoded["number"]))
    if kind == "Boolean":
        return wsa_rules.RuleValue.of_boolean(encoded["boolean"])
    return wsa_rules.RuleValue.of_text(encoded["text"])


def run(item, shape, wsa_rules):
    context = item["context"]
    run_context = wsa_rules.RulesRunContext(datetime.fromisoformat(context["evaluationTimeUtc"]), context["previousState"],
                                            context["emptyHistoryInputs"])
    try:
        result = wsa_rules.RulesRuntime.run(
            shape.program, {name: value_of(value, wsa_rules) for name, value in item["inputs"].items()},
            {name: value_of(value, wsa_rules) for name, value in item["settings"].items()}, run_context)
        return describe(result, wsa_rules)
    except wsa_rules.RuleExpressionException as error:
        return {"$failed": error.code, "message": error.message}


def execute(text, logic_module, wsa_rules):
    return logic_module.execute(wsa_rules.loads(text))


def arithmetic(case, wsa_rules):
    num = wsa_rules.Num
    math = wsa_rules.RuleMath
    operation, arguments = case[0], [num(argument) for argument in case[1:]] if case[0] != "parse" else case[1:]
    try:
        if operation == "parse":
            parsed = wsa_rules._parse_number(arguments[0])
            return "fail" if parsed is None else str(parsed)
        if operation == "format":
            return wsa_rules.RuleTemplate.render("{a}", {"a": wsa_rules.RuleValue.of_number(arguments[0])}, 500)
        results = {
            "add": lambda: arguments[0] + arguments[1],
            "subtract": lambda: arguments[0] - arguments[1],
            "multiply": lambda: arguments[0] * arguments[1],
            "divide": lambda: math.divide(arguments[0], arguments[1]),
            "negate": lambda: -arguments[0],
            "abs": lambda: math.abs(arguments[0]),
            "round": lambda: math.round(arguments[0], arguments[1]),
            "ceil": lambda: math.ceil(arguments[0], arguments[1]),
            "floor": lambda: math.floor(arguments[0], arguments[1]),
            "min": lambda: math.min(*arguments),
            "max": lambda: math.max(*arguments),
            "avg": lambda: math.avg(*arguments),
            "clamp": lambda: math.clamp(arguments[0], arguments[1], arguments[2]),
            "less": lambda: "true" if arguments[0] < arguments[1] else "false",
            "equal": lambda: "true" if arguments[0] == arguments[1] else "false",
        }
        return str(results[operation]())
    except wsa_rules.RuleExpressionException as error:
        return "failed " + error.code


if __name__ == "__main__":
    sys.exit(main())
