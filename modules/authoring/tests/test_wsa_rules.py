"""The kit's Python rules runtime on its own: .NET decimal arithmetic, reasons, settings and the host's refusals.

The app holds the whole runtime to the rules engine on every sample (RulesPythonParityChecks); these checks keep the file
sound wherever the kit's tests run, with values worked out by .NET.
"""
from __future__ import annotations

from datetime import datetime, timezone
from decimal import Decimal
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "python"))
from wsa_rules import (  # noqa: E402
    LogicModuleIdentity,
    Num,
    RuleExpressionException,
    RuleFormula,
    RuleMath,
    RulesModuleHost,
    RulesModuleInput,
    RulesModuleShape,
    RulesProgram,
    RulesProgramCalculation,
    RulesProgramRule,
    RulesProgramSetting,
    RulesProgramTable,
    RulesProgramTableRow,
    RulesRunContext,
    RulesRuntime,
    RuleTables,
    RuleTemplate,
    RuleValue,
    RuleValues,
    dumps,
    loads,
)

ASSET = "4f0c1f3e-0a59-4c55-9a43-7d2c1b9e6a10"


class Arithmetic(unittest.TestCase):
    """Each answer is what System.Decimal gives, scale included."""

    def test_division_keeps_net_scale(self):
        for left, right, expected in [("10", "3", "3.3333333333333333333333333333"), ("2", "3", "0.6666666666666666666666666667"),
                                      ("4.0", "2", "2.0"), ("4", "2.0", "2"), ("1.00", "1", "1.00"), ("1", "4", "0.25"),
                                      ("100", "3.0", "33.333333333333333333333333333"),
                                      ("0.0000000000000000000000000001", "2", "0")]:
            self.assertEqual(str(Num(left) / Num(right)), expected, f"{left} / {right}")

    def test_sums_and_products_keep_net_scale(self):
        self.assertEqual(str(Num("70.0") + 0), "70.0")
        self.assertEqual(str(Num("1.10") * Num("2.0")), "2.200")
        self.assertEqual(str(Num("1.0") - Num("1.0")), "0.0")
        self.assertEqual(str(Num("0.0000000000000000000000000001") * Num("0.1")), "0.0000000000000000000000000000")
        self.assertEqual(str(Num("0") * Num("0.5")), "0.0")
        self.assertEqual(str(Num("0") * Num("0.00000000507054850993")), "0")
        self.assertEqual(str(Num("0.0000000000000000000000000001") * Num("0.0000000000000000000000001")), "0")
        self.assertEqual(str(Num(1) / 7 * 7), "1.0000000000000000000000000003")

    def test_overflow_and_division_by_zero_fail_with_engine_codes(self):
        with self.assertRaises(RuleExpressionException) as raised:
            Num("79228162514264337593543950335") * Num("1.1")
        self.assertEqual(raised.exception.code, "RULE_EXPRESSION_OVERFLOW")
        with self.assertRaises(RuleExpressionException) as raised:
            Num(1) / 0
        self.assertEqual(raised.exception.code, "RULE_EXPRESSION_DIVIDE_BY_ZERO")

    def test_functions_round_like_net(self):
        self.assertEqual(str(RuleMath.round(Num("2.5"))), "3")
        self.assertEqual(str(RuleMath.round(Num("1.0"), Num(2))), "1.0")
        self.assertEqual(str(RuleMath.round(Num("1.005"), Num(2))), "1.01")
        self.assertEqual(str(RuleMath.ceil(Num("-0.5"))), "0")
        self.assertEqual(str(RuleMath.floor(Num("-0.5"))), "-1")
        self.assertEqual(str(RuleMath.ceil(Num("1.234"), Num(2))), "1.24")
        self.assertEqual(str(RuleMath.avg(Num(1), Num(2), Num(2))), "1.6666666666666666666666666667")
        self.assertEqual(str(RuleMath.clamp(Num("1.0"), Num(1), Num(2))), "1.0")

    def test_a_float_is_refused(self):
        with self.assertRaises(TypeError):
            Num(0.1)
        with self.assertRaises(TypeError):
            Num(1) + 0.1

    def test_reasons_round_to_two_decimals(self):
        values = {"a": RuleValue.of_number(Num("2.345")), "b": RuleValue.of_number(Num("-0.001"))}
        self.assertEqual(RuleTemplate.render("{a} and {b}, {{braces}}", values, 500), "2.35 and 0, {braces}")

    def test_reasons_write_remembered_values(self):
        values = {"Fill": RuleValue.of_number(Num("40")), RuleValues.previous_key("Peak"): RuleValue.of_number(Num("61.256")),
                  RuleValues.previous_key("Mode"): RuleValue.of_text("Climb")}
        self.assertEqual(RuleTemplate.render("{Fill} below {previous(Peak)}, was {PREVIOUS(Mode)}", values, 500),
                         "40 below 61.26, was Climb")
        self.assertEqual([(item.name, item.previous) for item in RuleTemplate.placeholders("{Fill}{previous(Peak)}")],
                         [("Fill", False), ("Peak", True)])
        with self.assertRaises(RuleExpressionException) as raised:
            RuleTemplate.render("Peak {previous(Fill)}", values, 500)
        self.assertEqual(raised.exception.code, RuleValues.NO_PREVIOUS_CODE)
        for text in ("{previous( Peak)}", "{previous(Peak}", "{prev(Peak)}", "{previous()}", "{(Peak)}", "{previous(1)}"):
            with self.assertRaises(RuleExpressionException) as raised:
                RuleTemplate.placeholders(text)
            self.assertEqual(raised.exception.code, RuleTemplate.INVALID_CODE, text)


def shape() -> RulesModuleShape:
    program = RulesProgram(
        settings=[RulesProgramSetting(id="Low", default=Num("70"), minimum=Num("0"), maximum=Num("100"))],
        calculations=[RulesProgramCalculation(id="Shortfall", formula=RuleFormula.for_number(
            "Low - Fillage", lambda values: values.number("Low") - values.number("Fillage")))],
        rules=[RulesProgramRule(id="Short", when=RuleFormula.for_bool("Shortfall > 0", lambda values: values.number("Shortfall") > 0),
                                reason="Short by {Shortfall}.", outcome_code="LOW_FILLAGE", title="Fillage is low")])
    return RulesModuleShape(LogicModuleIdentity("kit.rules", "1.0.0"), "well",
                            [RulesModuleInput("fill", "Fillage")], program, {"Shortfall": "%"})


def context(**changes) -> dict:
    text = ('{"executionId": "0e6c7a52-37b2-4d4e-8a35-3f5f8d6f2b41", "moduleIdentity": {"moduleId": "kit.rules", "version": "1.0.0"},'
            ' "correlationId": "kit", "evaluationTimeUtc": "2026-12-18T12:00:00+00:00", "parametersJson": "{\\"Low\\": 80.0}",'
            f' "assets": [{{"role": "Well", "assetId": "{ASSET}", "parameterOverridesJson": "{{}}"}}],'
            f' "inputs": [{{"requirementId": "FILL", "assetId": "{ASSET}", "quantity": "PumpFillage", "value": 55.5, "unit": "%",'
            ' "timestampUtc": "2026-12-18T12:00:00+00:00", "quality": "Good", "source": "kit", "text": null}],'
            ' "previousState": null}')
    parsed = loads(text)
    parsed.update(changes)
    return parsed


def _speeds(match: str) -> RulesProgramTable:
    rows = [RulesProgramTableRow([Num("4.5"), Num(600)], key=Num(2)), RulesProgramTableRow([Num("6.1"), Num(900)], key=Num(4)),
            RulesProgramTableRow([Num(8), Num(1000)], key=Num(7))]
    return RulesProgramTable("UnitSpeeds", ["MaxSpeed", "CornerSpeed"], rows, match)


class Tables(unittest.TestCase):
    """A table finds the row the SDK's RuleTables finds and works the value out as System.Decimal does."""

    def test_interpolate_draws_a_straight_line_between_rows(self):
        table = _speeds(RulesProgramTable.INTERPOLATE_MATCH)
        self.assertEqual(str(RuleTables.lookup(table, "CornerSpeed", Num(3))), "750")
        self.assertEqual(str(RuleTables.lookup(table, "MaxSpeed", Num("5.5"))), "7.05")
        self.assertEqual(str(RuleTables.lookup(table, "MaxSpeed", Num(5))), "6.7333333333333333333333333333")
        # On a row the row's own value comes back, scale and all.
        self.assertEqual(str(RuleTables.lookup(table, "MaxSpeed", Num("4.0"))), "6.1")
        self.assertTrue(RuleTables.in_table(table, Num(7)))
        self.assertFalse(RuleTables.in_table(table, Num("7.01")))
        self.assertFalse(RuleTables.in_table(table, Num("1.99")))

    def test_below_takes_the_last_row_at_or_below_the_key(self):
        table = _speeds(RulesProgramTable.BELOW_MATCH)
        self.assertEqual(str(RuleTables.lookup(table, "CornerSpeed", Num("3.99"))), "600")
        self.assertEqual(str(RuleTables.lookup(table, "CornerSpeed", Num(100))), "1000")
        self.assertTrue(RuleTables.in_table(table, Num(100)))
        self.assertFalse(RuleTables.in_table(table, Num(1)))

    def test_exact_and_text_keys_need_the_key_itself(self):
        table = _speeds(RulesProgramTable.EXACT_MATCH)
        self.assertEqual(str(RuleTables.lookup(table, "CornerSpeed", Num("4.00"))), "900")
        self.assertFalse(RuleTables.in_table(table, Num(3)))
        models = RulesProgramTable("Models", ["MaxSpm"], [RulesProgramTableRow([Num("6.5")], key_text="RF-1100")], text_keys=True)
        values = RuleValues({}, {"Models": models})
        self.assertEqual(str(values.lookup("Models", "MaxSpm", "RF-1100")), "6.5")
        self.assertTrue(values.in_table("Models", "RF-1100"))
        self.assertFalse(values.in_table("Models", "rf-1100"))

    def test_a_key_with_no_row_fails_with_the_engine_code(self):
        for match, key in [("exact", Num(3)), ("below", Num(1)), ("interpolate", Num(8))]:
            with self.assertRaises(RuleExpressionException) as raised:
                RuleTables.lookup(_speeds(match), "CornerSpeed", key)
            self.assertEqual(raised.exception.code, RuleTables.NO_ROW_CODE)
        with self.assertRaises(RuleExpressionException) as unknown:
            RuleValues({}, {}).lookup("Nowhere", "MaxSpeed", Num(1))
        self.assertEqual(unknown.exception.code, RuleTables.UNKNOWN_CODE)

    def test_a_run_reads_its_tables(self):
        program = RulesProgram(
            [], [RulesProgramCalculation("Corner", RuleFormula.for_number(
                "lookup(UnitSpeeds, CornerSpeed, Spm)", lambda values: values.lookup("UnitSpeeds", "CornerSpeed", values.number("Spm"))))],
            [RulesProgramRule("Always", RuleFormula.for_bool("true", lambda values: True), "Corner {Corner}.", "REPORT")],
            tables=[_speeds(RulesProgramTable.INTERPOLATE_MATCH)])
        run = RulesRuntime.run(program, {"Spm": RuleValue.of_number(Num(3))}, {})
        self.assertEqual(run.reason, "Corner 750.")


class Module(unittest.TestCase):
    def test_a_run_reaches_the_first_matching_rule(self):
        result = RulesRuntime.run(shape().program, {"Fillage": RuleValue.of_number(Num("55.5"))}, {},
                                  RulesRunContext(datetime(2026, 12, 18, tzinfo=timezone.utc)))
        self.assertEqual((result.outcome_code, result.reason, str(result.calculations["Shortfall"])),
                         ("LOW_FILLAGE", "Short by 14.5.", "14.5"))

    def test_the_host_reads_inputs_and_settings_and_builds_the_result(self):
        result = RulesModuleHost.execute(shape(), context())
        self.assertIsNone(result["failureCode"])
        self.assertEqual(result["outcomeCode"], "LOW_FILLAGE")
        self.assertEqual(result["engineeringResults"],
                         [{"id": "Shortfall", "assetId": ASSET, "quantity": "Shortfall", "value": Decimal("24.5"), "unit": "%"}])
        # The rule that decided, in the author's words, as the SDK's result reports it (gap 64).
        self.assertEqual(result["rule"], {"ruleId": "Short", "title": "Fillage is low", "reason": "Short by 24.5.",
                                          "reasonCode": None})
        self.assertIsNone(result["decisions"])
        self.assertIn('"value":24.5,', dumps(result))
        self.assertIn('"value": 24.5,', dumps(result, indent=2))

    def test_the_host_refuses_what_it_cannot_run(self):
        for name, changes, code in [
            ("another module", {"moduleIdentity": {"moduleId": "kit.rules", "version": "2.0.0"}}, "MODULE_DECLARATIVE_CONTEXT_INVALID"),
            ("no input", {"inputs": []}, "MODULE_DECLARATIVE_INPUT_UNAVAILABLE"),
            ("settings not an object", {"parametersJson": "[]"}, "CONFIGURED_LOGIC_PARAMETERS_INVALID"),
            ("a setting named twice", {"parametersJson": '{"Low": 1, "Low": 2}'}, "CONFIGURED_LOGIC_PARAMETERS_INVALID"),
            ("a setting above its maximum", {"parametersJson": '{"Low": 101}'}, "CONFIGURED_LOGIC_PARAMETERS_INVALID"),
            ("not a context", {"assets": "none"}, "MODULE_DECLARATIVE_CONTEXT_INVALID"),
        ]:
            with self.subTest(name):
                result = RulesModuleHost.execute(shape(), context(**changes))
                self.assertEqual((result["outcomeCode"], result["failureCode"]), (code, code))


if __name__ == "__main__":
    unittest.main()
