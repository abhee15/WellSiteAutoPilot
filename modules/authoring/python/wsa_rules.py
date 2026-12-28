"""WellSite AutoPilot rules runtime for Python modules written from rules.

A port of the module SDK's rules runtime (``WellSiteAutoPilot.ModuleSdk.Rules``, SDK 1.6.0) and of its rules host, so a
module written from rules in Python runs its rules the way the app runs them: settings held to their limits, constraints,
the previous state, audits, calculations, then the rules in order per decision with their limits, groups, alarms and
state, and the module result built from the run. The app holds this file to its own runtime on shared fixtures in CI.

Numbers are ``Num``: a decimal that works every operation out the way .NET's ``System.Decimal`` does (28 decimals at most,
a 96-bit coefficient, halves rounded to even, overflow failing the run with the rules engine's code), so a result is the
same to the last digit. Write a literal as ``Num("1.5")``, never as a float.

Standard library only; Python 3.10 or later. No I/O, no clock, no randomness: the host passes everything in.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from decimal import ROUND_CEILING, ROUND_FLOOR, ROUND_HALF_UP, Context, Decimal, InvalidOperation
import json
import re
from typing import Any, Callable, Iterable, Mapping, Sequence
import uuid

SDK_VERSION = "1.6.0"

__all__ = [
    "SDK_VERSION", "Num", "RuleValueKind", "RuleValue", "RuleExpressionException", "RuleValues", "RuleMath",
    "RuleTemplatePlaceholder", "RuleTemplate", "RuleFormula", "RulesProgramSetting", "RulesProgramCalculation",
    "RulesProgramAlarm",
    "RulesProgramState", "RulesProgramAuditFailure", "RulesProgramAudit", "RulesProgramRecommendation",
    "RulesProgramInvariant", "RulesProgramGroup", "RulesProgramStateUpdate", "RulesProgramRule", "RulesProgramDecision",
    "RulesProgramTable", "RulesProgramTableRow", "RuleTables", "RulesProgram", "RulesTraceStep", "RulesProposal", "RulesAuditResult", "RulesAlarmIntent", "RulesGroupMember",
    "RulesRollbackStep", "RulesGroupResult", "RulesRunContext", "RulesRunResult", "RulesDecisionResult", "RulesRuntime",
    "LogicModuleIdentity", "RulesModuleInput", "RulesModuleShape", "RulesModuleException", "RulesModuleHost", "loads",
    "dumps",
]

# --------------------------------------------------------------------------------------------------------------------
# Numbers
# --------------------------------------------------------------------------------------------------------------------

_MAX_COEFFICIENT = (1 << 96) - 1
_MAX_WORD = (1 << 32) - 1
_MAX_SCALE = 28
_MAX_DIGITS = len(str(_MAX_COEFFICIENT))
# Wide enough that adding or multiplying two decimals is exact before it is fitted back into the decimal range.
_EXACT = Context(prec=200, Emax=999_999, Emin=-999_999, traps=[InvalidOperation])
_new_decimal = Decimal.__new__


def _parts(value: Decimal) -> tuple[bool, int, int]:
    """The sign, coefficient and scale of a finite decimal with no positive exponent."""
    sign, digits, exponent = value.as_tuple()
    coefficient = int("".join(map(str, digits))) if digits else 0
    return bool(sign), coefficient, -exponent


def _round_half_even(coefficient: int, places: int) -> int:
    if places <= 0:
        return coefficient
    power = 10 ** places
    quotient, remainder = divmod(coefficient, power)
    twice = remainder * 2
    if twice > power or (twice == power and quotient & 1):
        quotient += 1
    return quotient


def _make(negative: bool, coefficient: int, scale: int) -> "Num":
    # Zero has no sign, as .NET writes it.
    return _new_decimal(Num, (1 if negative and coefficient else 0, tuple(map(int, str(coefficient))), -scale))


def _fit(value: Decimal) -> "Num":
    """The decimal .NET would hold for an exact result: at most 28 decimals and a 96-bit coefficient, halves to even."""
    if not value.is_finite():
        raise RuleMath.overflow()
    sign, digits, exponent = value.as_tuple()
    if exponent > 0:
        if digits != (0,) and len(digits) + exponent > _MAX_DIGITS:
            raise RuleMath.overflow()
        value = value.scaleb(0, _EXACT).quantize(Decimal(1), context=_EXACT)
        sign, digits, exponent = value.as_tuple()
    scale = -exponent
    coefficient = int("".join(map(str, digits))) if digits else 0
    if scale > _MAX_SCALE or coefficient > _MAX_COEFFICIENT:
        target = min(scale, _MAX_SCALE)
        if scale - target > len(digits) + 1:
            # Every digit falls below half of the smallest unit kept.
            coefficient = 0
        else:
            while True:
                rounded = _round_half_even(coefficient, scale - target)
                if rounded <= _MAX_COEFFICIENT:
                    break
                if target == 0:
                    raise RuleMath.overflow()
                target -= 1
            coefficient = rounded
        scale = target
    return _make(bool(sign), coefficient, scale)


def _operand(value: Any) -> "Num | Any":
    if isinstance(value, Num):
        return value
    if isinstance(value, bool) or not isinstance(value, (int, Decimal)):
        return NotImplemented
    return Num(value)


def _multiply(left: "Num", right: "Num") -> "Num":
    """Multiplication as .NET does it, down to the scale of a zero: .NET gives a plain 0 when a product of two coefficients
    of 32 bits would need more than 47 decimals, and when the product is zero and either coefficient is wider than 32 bits;
    any other product is exact, then fitted."""
    _, left_coefficient, left_scale = _parts(left)
    _, right_coefficient, right_scale = _parts(right)
    narrow = left_coefficient <= _MAX_WORD and right_coefficient <= _MAX_WORD
    if (narrow and left_scale + right_scale > _MAX_SCALE + 19) or \
            (not narrow and (left_coefficient == 0 or right_coefficient == 0)):
        return _ZERO
    return _fit(_EXACT.multiply(left, right))


def _divide(left: "Num", right: "Num") -> "Num":
    """Division as .NET does it: exact at the natural scale when it can be, otherwise as many decimals as fit, rounded."""
    if right.is_zero():
        raise RuleExpressionException("RULE_EXPRESSION_DIVIDE_BY_ZERO", "Division by zero.")
    left_negative, numerator, left_scale = _parts(left)
    right_negative, denominator, right_scale = _parts(right)
    negative = left_negative != right_negative
    scale = left_scale - right_scale
    if scale < 0:
        numerator *= 10 ** -scale
        scale = 0
    quotient, remainder = divmod(numerator, denominator)
    if remainder == 0:
        if quotient > _MAX_COEFFICIENT:
            raise RuleMath.overflow()
        return _make(negative, quotient, scale)
    target = _MAX_SCALE
    while True:
        quotient, remainder = divmod(numerator * 10 ** (target - scale), denominator)
        twice = remainder * 2
        if twice > denominator or (twice == denominator and quotient & 1):
            quotient += 1
        if quotient <= _MAX_COEFFICIENT:
            break
        if target == scale:
            raise RuleMath.overflow()
        target -= 1
    # A quotient that was not exact keeps no trailing zeros.
    while target > 0 and quotient % 10 == 0:
        quotient //= 10
        target -= 1
    return _make(negative, quotient, target)


class Num(Decimal):
    """A rules number: a decimal whose arithmetic is .NET's ``System.Decimal`` arithmetic, written the way .NET writes it.

    ``+``, ``-``, ``*`` and ``/`` keep the scale .NET keeps (``Num("70.0") + 0`` is ``70.0``) and fail with the rules
    engine's overflow and division codes. Comparisons are by value. Make one from text, an int or a Decimal; a float is
    refused because it is not the number it was written as.
    """

    __slots__ = ()

    def __new__(cls, value: Any = 0) -> "Num":
        if isinstance(value, Num):
            return value
        if isinstance(value, bool) or isinstance(value, float):
            raise TypeError("A Num is made from text, an int or a Decimal; write Num(\"1.5\") for 1.5.")
        if isinstance(value, str):
            try:
                value = Decimal(value)
            except InvalidOperation:
                raise ValueError(f"'{value}' is not a number.") from None
        if not isinstance(value, (int, Decimal)):
            raise TypeError(f"A Num cannot be made from {type(value).__name__}.")
        return _fit(Decimal(value))

    def __add__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _fit(_EXACT.add(self, other))

    def __radd__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _fit(_EXACT.add(other, self))

    def __sub__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _fit(_EXACT.subtract(self, other))

    def __rsub__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _fit(_EXACT.subtract(other, self))

    def __mul__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _multiply(self, other)

    def __rmul__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _multiply(other, self)

    def __truediv__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _divide(self, other)

    def __rtruediv__(self, other: Any) -> "Num":
        other = _operand(other)
        return other if other is NotImplemented else _divide(other, self)

    def __neg__(self) -> "Num":
        return _fit(self.copy_negate())

    def __pos__(self) -> "Num":
        return self

    def __abs__(self) -> "Num":
        return _fit(self.copy_abs())

    def _unsupported(self, *_: Any) -> Any:
        raise TypeError("The rules language has +, -, * and / only; use RuleMath for anything else.")

    __floordiv__ = __rfloordiv__ = __mod__ = __rmod__ = __divmod__ = __rdivmod__ = _unsupported
    __pow__ = __rpow__ = _unsupported

    def __str__(self) -> str:
        text = format(self.copy_abs(), "f")
        return "-" + text if self.is_signed() and not self.is_zero() else text

    def __repr__(self) -> str:
        return f'Num("{self}")'


_ZERO = Num(0)
_TWO = Num(2)

# .NET's char.IsWhiteSpace: the space separators, the line and paragraph separators, and U+0009 to U+000D and U+0085.
_WHITESPACE = "\t\n\v\f\r \x85\xa0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a" \
              "\u2028\u2029\u202f\u205f\u3000"


def _blank(text: str | None) -> bool:
    return text is None or text.strip(_WHITESPACE) == ""


def _trim(text: str) -> str:
    return text.strip(_WHITESPACE)


# decimal.TryParse with NumberStyles.Number and the invariant culture: white space at either end, one sign before or
# after, digits with group separators, and a decimal point. No exponent.
_NUMBER_STYLE = re.compile(r"[\t\n\v\f\r ]*([+-])?([0-9][0-9,]*)?(?:\.([0-9]*))?([+-])?[\t\n\v\f\r ]*")


def _parse_number(text: str) -> Num | None:
    match = _NUMBER_STYLE.fullmatch(text)
    if match is None:
        return None
    lead, whole, fraction, trail = match.groups()
    if (lead and trail) or (not whole and not fraction):
        return None
    digits = ("-" if (lead or trail) == "-" else "") + (whole or "0").replace(",", "")
    if fraction:
        digits += "." + fraction
    try:
        return Num(digits)
    except RuleExpressionException:
        # Outside the decimal range: .NET does not parse it either.
        return None


def _utf16_length(text: str) -> int:
    return len(text) + sum(1 for character in text if ord(character) > 0xFFFF)


def _utf16_cut(text: str, length: int) -> str:
    """The first ``length`` UTF-16 code units of the text, as .NET cuts a string."""
    if _utf16_length(text) <= length:
        return text
    return text.encode("utf-16-le", "surrogatepass")[:length * 2].decode("utf-16-le", "surrogatepass")


def _same_ignoring_case(left: str, right: str) -> bool:
    """.NET's OrdinalIgnoreCase: each character compared by its simple upper-case mapping."""
    if len(left) != len(right):
        return False
    for one, two in zip(left, right, strict=True):
        if one != two and _upper(one) != _upper(two):
            return False
    return True


def _upper(character: str) -> str:
    upper = character.upper()
    return upper if len(upper) == 1 else character


# --------------------------------------------------------------------------------------------------------------------
# Values, formulas and the functions formulas call
# --------------------------------------------------------------------------------------------------------------------


class RuleValueKind:
    NUMBER = "Number"
    BOOLEAN = "Boolean"
    TEXT = "Text"


@dataclass(frozen=True)
class RuleValue:
    """A value a rules module works with: a decimal number, a true/false, or a piece of text."""

    kind: str
    number: Num = _ZERO
    boolean: bool = False
    text: str = ""

    @staticmethod
    def of_number(value: Any) -> "RuleValue":
        return RuleValue(RuleValueKind.NUMBER, Num(value))

    @staticmethod
    def of_boolean(value: bool) -> "RuleValue":
        return RuleValue(RuleValueKind.BOOLEAN, boolean=bool(value))

    @staticmethod
    def of_text(value: str) -> "RuleValue":
        return RuleValue(RuleValueKind.TEXT, text=value)

    def __str__(self) -> str:
        if self.kind == RuleValueKind.NUMBER:
            return str(self.number)
        if self.kind == RuleValueKind.BOOLEAN:
            return "true" if self.boolean else "false"
        return self.text


class RuleExpressionException(Exception):
    """A failure with a stable code; value_name is the value a run had no value for, when that is the failure."""

    def __init__(self, code: str, message: str, position: int = -1, value_name: str | None = None) -> None:
        super().__init__(message)
        self.code = code
        self.message = message
        self.position = position
        self.value_name = value_name


class RuleValues:
    """The named values a formula reads in one run: inputs, settings, calculations so far and the previous state; and the
    module's lookup tables, which lookup and in_table read."""

    MISSING_VALUE_CODE = "RULE_EXPRESSION_MISSING_VALUE"
    NO_PREVIOUS_CODE = "RULES_STATE_NO_PREVIOUS"

    def __init__(self, values: Mapping[str, RuleValue], tables: Mapping[str, "RulesProgramTable"] | None = None) -> None:
        self.all = values
        self.tables: Mapping[str, RulesProgramTable] = tables if tables is not None else {}

    @staticmethod
    def previous_key(name: str) -> str:
        return "previous:" + name

    def value(self, name: str) -> RuleValue:
        found = self.all.get(name)
        if found is None:
            raise RuleValues.missing_value(name)
        return found

    def number(self, name: str) -> Num:
        return self.value(name).number

    def boolean(self, name: str) -> bool:
        return self.value(name).boolean

    def text(self, name: str) -> str:
        return self.value(name).text

    def has(self, name: str) -> bool:
        """True when the name has a value in this run, as hasValue tests an optional input or setting."""
        return name in self.all

    def previous(self, name: str) -> RuleValue:
        found = self.all.get(RuleValues.previous_key(name))
        if found is None:
            raise RuleValues.no_previous(name)
        return found

    def has_previous(self, name: str) -> bool:
        return RuleValues.previous_key(name) in self.all

    def lookup(self, table: str, column: str, key: "Num | str") -> Num:
        """The value of a column of a lookup table for a key, as lookup(Table, Column, key) reads it."""
        return RuleTables.lookup(self._table(table), column, key)

    def in_table(self, table: str, key: "Num | str") -> bool:
        """True when lookup finds a value for the key, as inTable(Table, key) tests it."""
        return RuleTables.in_table(self._table(table), key)

    def _table(self, name: str) -> "RulesProgramTable":
        found = self.tables.get(name)
        if found is None:
            raise RuleExpressionException(RuleTables.UNKNOWN_CODE, f"'{name}' is not a table of this module.")
        return found

    @staticmethod
    def missing_value(name: str, position: int = -1) -> RuleExpressionException:
        return RuleExpressionException(
            RuleValues.MISSING_VALUE_CODE,
            f"'{name}' has no value in this run. Test an optional input or setting with hasValue({name}) before using it.",
            position, name)

    @staticmethod
    def no_previous(name: str, position: int = -1) -> RuleExpressionException:
        return RuleExpressionException(
            RuleValues.NO_PREVIOUS_CODE,
            f"'{name}' has no value from a previous run. Test hasPrevious({name}) before using previous.", position)


def _math_max(left: Num, right: Num) -> Num:
    # Math.Max keeps the first of two equal values, Math.Min the second; the scale shows which one it kept.
    return left if left >= right else right


def _math_min(left: Num, right: Num) -> Num:
    return left if left < right else right


class RuleMath:
    """The arithmetic and functions a rules formula uses, failing with the same codes as the rules engine."""

    @staticmethod
    def overflow() -> RuleExpressionException:
        return RuleExpressionException("RULE_EXPRESSION_OVERFLOW", "A number is too large.")

    @staticmethod
    def divide(left: Num, right: Num) -> Num:
        return _divide(Num(left), Num(right))

    @staticmethod
    def min(*numbers: Num) -> Num:
        result = Num(numbers[0])
        for number in numbers[1:]:
            if number < result:
                result = Num(number)
        return result

    @staticmethod
    def max(*numbers: Num) -> Num:
        result = Num(numbers[0])
        for number in numbers[1:]:
            if number > result:
                result = Num(number)
        return result

    @staticmethod
    def avg(*numbers: Num) -> Num:
        total = _ZERO
        for number in numbers:
            total = total + number
        return total / Num(len(numbers))

    @staticmethod
    def abs(value: Num) -> Num:
        return abs(Num(value))

    @staticmethod
    def round(value: Num, decimals: Num = _ZERO) -> Num:
        """Rounds to 0 to 10 decimals; halves round away from zero. A value with fewer decimals is left as it is."""
        value = Num(value)
        places = RuleMath._places(decimals)
        if _parts(value)[2] <= places:
            return value
        return _fit(value.quantize(Decimal(1).scaleb(-places), rounding=ROUND_HALF_UP, context=_EXACT))

    @staticmethod
    def ceil(value: Num, decimals: Num = _ZERO) -> Num:
        return RuleMath._scaled(value, decimals, ROUND_CEILING)

    @staticmethod
    def floor(value: Num, decimals: Num = _ZERO) -> Num:
        return RuleMath._scaled(value, decimals, ROUND_FLOOR)

    @staticmethod
    def clamp(value: Num, lowest: Num, highest: Num) -> Num:
        return _math_min(_math_max(Num(value), Num(lowest)), Num(highest))

    @staticmethod
    def _places(decimals: Num) -> int:
        return int(_math_min(_math_max(Num(decimals), _ZERO), Num(10)))

    @staticmethod
    def _integral(value: Num, rounding: str) -> Num:
        return _fit(value.to_integral_value(rounding=rounding, context=_EXACT))

    @staticmethod
    def _scaled(value: Num, decimals: Num, rounding: str) -> Num:
        factor = Num(10 ** RuleMath._places(decimals))
        return RuleMath._integral(Num(value) * factor, rounding) / factor


@dataclass(frozen=True)
class RuleTemplatePlaceholder:
    """One placeholder of a reason: {Name} writes an input, setting or calculation of the run, and {previous(Name)} the
    value a state item had after the last completed run, as previous(Name) reads it in a formula."""

    name: str
    previous: bool = False

    @property
    def key(self) -> str:
        return RuleValues.previous_key(self.name) if self.previous else self.name


class RuleTemplate:
    """The text of a rule reason with placeholders: {Name} for an input, setting or calculation, and {previous(Name)} for
    the value a state item had after the last completed run. "{{" and "}}" write a brace. Numbers are rounded to two
    decimals and written without trailing zeros."""

    INVALID_CODE = "RULES_REASON_TEMPLATE_INVALID"
    _PREVIOUS_FUNCTION = "previous"

    @staticmethod
    def placeholders(template: str) -> list[RuleTemplatePlaceholder]:
        found: list[RuleTemplatePlaceholder] = []
        RuleTemplate._walk(template, lambda _: None, found.append)
        return found

    @staticmethod
    def render(template: str, values: Mapping[str, RuleValue], maximum_length: int) -> str:
        parts: list[str] = []

        def write(placeholder: RuleTemplatePlaceholder) -> None:
            value = values.get(placeholder.key)
            if value is not None:
                parts.append(RuleTemplate._format(value))
            elif placeholder.previous:
                raise RuleExpressionException(
                    RuleValues.NO_PREVIOUS_CODE,
                    f"'{placeholder.name}' has no value from a previous run, so the reason cannot be written. "
                    f"Name previous({placeholder.name}) in a reason only where hasPrevious({placeholder.name}) is true.")
            else:
                raise RuleExpressionException(
                    "RULES_VALUE_MISSING", f"'{placeholder.name}' has no value in this run, so the reason cannot be written.")

        RuleTemplate._walk(template, parts.append, write)
        return _utf16_cut("".join(parts), maximum_length)

    @staticmethod
    def _format(value: RuleValue) -> str:
        if value.kind == RuleValueKind.NUMBER:
            rounded = RuleMath.round(value.number, _TWO)
            text = format(rounded.copy_abs(), "f")
            if "." in text:
                text = text.rstrip("0").rstrip(".")
            return "-" + text if rounded < 0 and text != "0" else text
        if value.kind == RuleValueKind.BOOLEAN:
            return "true" if value.boolean else "false"
        return value.text

    @staticmethod
    def _invalid() -> RuleExpressionException:
        return RuleExpressionException(
            RuleTemplate.INVALID_CODE,
            "A reason uses {Name} for a value and {previous(Name)} for a remembered one; write {{ or }} for a brace.")

    @staticmethod
    def _walk(template: str, literal: Callable[[str], Any],
              placeholder: Callable[[RuleTemplatePlaceholder], Any]) -> None:
        index = 0
        while index < len(template):
            character = template[index]
            following = template[index + 1] if index + 1 < len(template) else ""
            if character == "{" and following == "{":
                literal("{")
                index += 1
            elif character == "}" and following == "}":
                literal("}")
                index += 1
            elif character == "{":
                end = template.find("}", index + 1)
                placeholder(RuleTemplate._read("" if end < 0 else template[index + 1:end]))
                index = end
            elif character == "}":
                raise RuleTemplate._invalid()
            else:
                literal(character)
            index += 1

    @staticmethod
    def _read(text: str) -> RuleTemplatePlaceholder:
        """A name, or previous(Name) with nothing else inside the brackets; "previous" is written in any case of its ASCII
        letters, as a formula's function names are."""
        if _is_name(text):
            return RuleTemplatePlaceholder(text)
        opening = text.find("(")
        function = text[:opening] if opening > 0 else ""
        if (_is_name(function) and function.lower() == RuleTemplate._PREVIOUS_FUNCTION and text.endswith(")")
                and _is_name(text[opening + 1:-1])):
            return RuleTemplatePlaceholder(text[opening + 1:-1], True)
        raise RuleTemplate._invalid()


def _is_name(text: str) -> bool:
    return (bool(text) and _ascii_letter(text[0])
            and all(_ascii_letter(item) or "0" <= item <= "9" or item == "_" for item in text))


def _ascii_letter(character: str) -> bool:
    return "a" <= character <= "z" or "A" <= character <= "Z"


class RuleFormula:
    """A formula of a rules module: its text, which messages and the trace quote, and how it is worked out."""

    __slots__ = ("text", "_evaluate")

    def __init__(self, text: str, evaluate: Callable[[RuleValues], RuleValue]) -> None:
        if not isinstance(text, str):
            raise TypeError("A formula's text is a string.")
        self.text = text
        self._evaluate = evaluate

    @staticmethod
    def for_number(text: str, evaluate: Callable[[RuleValues], Num]) -> "RuleFormula":
        """A formula that works out a number."""
        def number(values: RuleValues) -> RuleValue:
            result = evaluate(values)
            if isinstance(result, bool) or not isinstance(result, (int, Decimal)):
                raise TypeError(f"The formula '{text}' must work out a number.")
            return RuleValue.of_number(result)
        return RuleFormula(text, number)

    @staticmethod
    def for_bool(text: str, evaluate: Callable[[RuleValues], bool]) -> "RuleFormula":
        """A formula that is true or false."""
        def boolean(values: RuleValues) -> RuleValue:
            result = evaluate(values)
            if not isinstance(result, bool):
                raise TypeError(f"The formula '{text}' must be true or false.")
            return RuleValue.of_boolean(result)
        return RuleFormula(text, boolean)

    @staticmethod
    def for_text(text: str, evaluate: Callable[[RuleValues], str]) -> "RuleFormula":
        """A formula that works out a piece of text, such as an enum value."""
        def piece(values: RuleValues) -> RuleValue:
            result = evaluate(values)
            if not isinstance(result, str):
                raise TypeError(f"The formula '{text}' must work out a piece of text.")
            return RuleValue.of_text(result)
        return RuleFormula(text, piece)

    def evaluate(self, values: RuleValues) -> RuleValue:
        return self._evaluate(values)

    def __repr__(self) -> str:
        return f"RuleFormula({self.text!r})"


# --------------------------------------------------------------------------------------------------------------------
# The program
# --------------------------------------------------------------------------------------------------------------------


@dataclass(frozen=True)
class RulesProgramSetting:
    """A setting the module reads: a number held to its range, a yes or no, or one of a list of text values. An optional
    setting has no default: a run that is not given a value leaves it out."""

    NUMBER_KIND = "number"
    BOOL_KIND = "bool"
    ENUM_KIND = "enum"

    id: str
    kind: str = "number"
    default: Num | None = None
    minimum: Num | None = None
    maximum: Num | None = None
    values: Sequence[str] | None = None
    default_value: str | None = None
    optional: bool = False


@dataclass(frozen=True)
class RulesProgramCalculation:
    """A value worked out from inputs, settings and earlier calculations; a condition is a yes or no one."""

    id: str
    formula: RuleFormula
    is_condition: bool = False


@dataclass(frozen=True)
class RulesProgramAlarm:
    """An alarm a rule or audit asks to raise or clear."""

    SET_ACTION = "set"
    CLEAR_ACTION = "clear"

    id: str
    action: str


@dataclass(frozen=True)
class RulesProgramState:
    """A value kept between runs of the same logic on the same asset."""

    NUMBER_KIND = "number"
    BOOL_KIND = "bool"
    TEXT_KIND = "text"

    name: str
    kind: str


@dataclass(frozen=True)
class RulesProgramAuditFailure:
    """What happens when an audit fails: the outcome, a reason code, an optional templated reason and an alarm."""

    outcome_code: str
    reason_code: str | None = None
    reason: str | None = None
    alarm: RulesProgramAlarm | None = None


@dataclass(frozen=True)
class RulesProgramAudit:
    """A check run before the calculations: every listed element must equal expected, or check must be true."""

    id: str
    on_fail: RulesProgramAuditFailure
    elements: Sequence[str] | None = None
    expected: str | None = None
    check: RuleFormula | None = None

    @property
    def is_formula(self) -> bool:
        return self.check is not None


@dataclass(frozen=True)
class RulesProgramRecommendation:
    """A proposal to change a setpoint: value is worked out, then held inside the limits (a named limit wins over a
    fixed one), never further from current_value than maximum_change, kept still within deadband and rounded to
    increment."""

    setpoint: str
    value: RuleFormula
    unit: str | None = None
    current_value: str | None = None
    minimum: Num | None = None
    maximum: Num | None = None
    maximum_change: Num | None = None
    minimum_from: str | None = None
    maximum_from: str | None = None
    maximum_change_from: str | None = None
    command: str | None = None
    deadband: Num | None = None
    increment: Num | None = None


@dataclass(frozen=True)
class RulesProgramInvariant:
    """A condition every proposed set of a group's values must meet, or the group is held with this outcome."""

    id: str
    condition: RuleFormula
    reason: str
    outcome_code: str
    reason_code: str | None = None


@dataclass(frozen=True)
class RulesProgramGroup:
    """Setpoints a rule changes together, all or none."""

    members: Sequence[RulesProgramRecommendation]
    invariants: Sequence[RulesProgramInvariant] | None = None


@dataclass(frozen=True)
class RulesProgramStateUpdate:
    """A state item a rule sets when it decides, in the order written."""

    name: str
    value: RuleFormula


@dataclass(frozen=True)
class RulesProgramRule:
    """One ordered rule: the first whose when is true decides. once_per "day" skips a rule that already decided today.
    decision names the decision the rule belongs to in a module that makes several."""

    id: str
    when: RuleFormula
    reason: str
    outcome_code: str
    title: str | None = None
    recommend: RulesProgramRecommendation | None = None
    reason_code: str | None = None
    alarm: RulesProgramAlarm | None = None
    set: Sequence[RulesProgramStateUpdate] | None = None
    once_per: str | None = None
    group: RulesProgramGroup | None = None
    decision: str | None = None


@dataclass(frozen=True)
class RulesProgramDecision:
    """One decision of a module that makes several, with an optional title for people."""

    id: str
    title: str | None = None


@dataclass(frozen=True)
class RulesProgramTableRow:
    """One row of a lookup table: its key (key for a number, key_text for text) and one value for each column."""

    values: Sequence[Num]
    key: Num | None = None
    key_text: str | None = None


@dataclass(frozen=True)
class RulesProgramTable:
    """A lookup table of a rules module: engineering data the logic reads, the same for every asset it runs on. match says
    how a key finds a row: "exact" the row with that key, "below" the last row whose key is at or below it, "interpolate"
    the straight line between the rows on either side. Number keys rise strictly from row to row."""

    EXACT_MATCH = "exact"
    BELOW_MATCH = "below"
    INTERPOLATE_MATCH = "interpolate"

    id: str
    columns: Sequence[str]
    rows: Sequence[RulesProgramTableRow]
    match: str = "exact"
    text_keys: bool = False


class RuleTables:
    """How a rules formula reads a lookup table, as the module SDK's RuleTables does: the same row, the same value to the
    last digit, the same failure codes."""

    NO_ROW_CODE = "RULES_TABLE_NO_ROW"
    UNKNOWN_CODE = "RULES_TABLE_UNKNOWN"

    @staticmethod
    def lookup(table: RulesProgramTable, column: str, key: "Num | str") -> Num:
        at = RuleTables._column(table, column)
        if isinstance(key, str):
            RuleTables._require_text(table)
            for row in table.rows:
                if row.key_text == key:
                    return row.values[at]
            raise RuleTables._no_text_row(table, key)
        RuleTables._require_numbers(table)
        rows = table.rows
        index = RuleTables._last_at_or_below(rows, key)
        if table.match == RulesProgramTable.EXACT_MATCH:
            if index < 0 or rows[index].key != key:
                raise RuleTables._no_row(table, key)
            return rows[index].values[at]
        if table.match == RulesProgramTable.BELOW_MATCH:
            if index < 0:
                raise RuleTables._no_row(table, key)
            return rows[index].values[at]
        if table.match == RulesProgramTable.INTERPOLATE_MATCH:
            if index < 0:
                raise RuleTables._no_row(table, key)
            low = rows[index]
            if low.key == key:
                return low.values[at]
            if index + 1 >= len(rows):
                raise RuleTables._no_row(table, key)
            high = rows[index + 1]
            v0 = low.values[at]
            # v0 + (v1 - v0) * (key - k0) / (k1 - k0), in this order, so every runner rounds the same way.
            return v0 + RuleMath.divide((high.values[at] - v0) * (key - low.key), high.key - low.key)
        raise RuleExpressionException(
            RuleTables.UNKNOWN_CODE, f"The table '{table.id}' has a match the runtime does not know: '{table.match}'.")

    @staticmethod
    def in_table(table: RulesProgramTable, key: "Num | str") -> bool:
        if isinstance(key, str):
            RuleTables._require_text(table)
            return any(row.key_text == key for row in table.rows)
        RuleTables._require_numbers(table)
        rows = table.rows
        index = RuleTables._last_at_or_below(rows, key)
        if table.match == RulesProgramTable.EXACT_MATCH:
            return index >= 0 and rows[index].key == key
        if table.match == RulesProgramTable.BELOW_MATCH:
            return index >= 0
        if table.match == RulesProgramTable.INTERPOLATE_MATCH:
            return index >= 0 and (rows[index].key == key or index + 1 < len(rows))
        raise RuleExpressionException(
            RuleTables.UNKNOWN_CODE, f"The table '{table.id}' has a match the runtime does not know: '{table.match}'.")

    @staticmethod
    def _column(table: RulesProgramTable, column: str) -> int:
        for index, name in enumerate(table.columns):
            if name == column:
                return index
        raise RuleExpressionException(RuleTables.UNKNOWN_CODE, f"The table '{table.id}' has no column '{column}'.")

    @staticmethod
    def _require_numbers(table: RulesProgramTable) -> None:
        if table.text_keys:
            raise RuleExpressionException(RuleTables.UNKNOWN_CODE, f"The table '{table.id}' is keyed by text, not by a number.")

    @staticmethod
    def _require_text(table: RulesProgramTable) -> None:
        if not table.text_keys:
            raise RuleExpressionException(RuleTables.UNKNOWN_CODE, f"The table '{table.id}' is keyed by a number, not by text.")

    @staticmethod
    def _last_at_or_below(rows: Sequence[RulesProgramTableRow], key: Num) -> int:
        low, high, found = 0, len(rows) - 1, -1
        while low <= high:
            middle = low + (high - low) // 2
            if rows[middle].key <= key:
                found = middle
                low = middle + 1
            else:
                high = middle - 1
        return found

    @staticmethod
    def _no_row(table: RulesProgramTable, key: Num) -> RuleExpressionException:
        where = "." if table.match == RulesProgramTable.EXACT_MATCH else " in its range."
        return RuleExpressionException(
            RuleTables.NO_ROW_CODE,
            f"The table '{table.id}' has no row for {key}{where} Test inTable({table.id}, ...) before reading it.")

    @staticmethod
    def _no_text_row(table: RulesProgramTable, key: str) -> RuleExpressionException:
        return RuleExpressionException(
            RuleTables.NO_ROW_CODE,
            f"The table '{table.id}' has no row for \"{key}\". Test inTable({table.id}, ...) before reading it.")


@dataclass(frozen=True)
class RulesProgram:
    """The logic of a rules module, ready to run."""

    settings: Sequence[RulesProgramSetting]
    calculations: Sequence[RulesProgramCalculation]
    rules: Sequence[RulesProgramRule]
    constraints: Sequence[RuleFormula] | None = None
    audits: Sequence[RulesProgramAudit] | None = None
    report_all_audits: bool = False
    state: Sequence[RulesProgramState] | None = None
    clear_alarms: Sequence[str] | None = None
    decisions: Sequence[RulesProgramDecision] | None = None
    tables: Sequence[RulesProgramTable] | None = None

    def tables_by_id(self) -> dict[str, RulesProgramTable]:
        """The lookup tables by id, as a run's formulas read them."""
        return {table.id: table for table in self.tables or []}

    def rules_of(self, decision: str) -> list[RulesProgramRule]:
        """The rules of one decision, in their order."""
        return [rule for rule in self.rules if rule.decision == decision]


# --------------------------------------------------------------------------------------------------------------------
# What a run did
# --------------------------------------------------------------------------------------------------------------------


@dataclass(frozen=True)
class RulesTraceStep:
    """A step recorded while a rules module ran, so a result can be explained."""

    kind: str
    id: str
    detail: str


@dataclass(frozen=True)
class RulesProposal:
    """What a run proposes: a setpoint, the value after limits, and why."""

    setpoint: str
    requested_value: Num
    suggested_value: Num
    unit: str | None
    limited: bool
    reason: str
    command: str | None = None
    reason_code: str | None = None


@dataclass(frozen=True)
class RulesAuditResult:
    id: str
    passed: bool
    missing: Sequence[str]
    mismatched: Sequence[str]


@dataclass(frozen=True)
class RulesAlarmIntent:
    """An alarm the run asks to raise or clear. Evidence only: nothing is written to an alarm system."""

    id: str
    action: str
    source: str


@dataclass(frozen=True)
class RulesGroupMember:
    """One setpoint of an action group: what the rule asked for, the value after its limits, and the value before."""

    setpoint: str
    requested_value: Num
    suggested_value: Num
    previous_value: Num
    unit: str | None
    limited: bool
    changed: bool
    command: str | None


@dataclass(frozen=True)
class RulesRollbackStep:
    """A step of a rollback plan: the value a setpoint had before the group changed it."""

    setpoint: str
    value: Num
    unit: str | None


@dataclass(frozen=True)
class RulesGroupResult:
    """The setpoints a rule changes together: "proposed" with a rollback plan, or "held" when failed_invariant was not
    met. Evidence only: no rollback is ever run."""

    PROPOSED_STATUS = "proposed"
    HELD_STATUS = "held"

    rule_id: str
    status: str
    members: Sequence[RulesGroupMember]
    rollback: Sequence[RulesRollbackStep]
    failed_invariant: str | None


@dataclass(frozen=True)
class RulesRunContext:
    """What a run may know beyond its inputs: when it evaluates, the state the last completed run left, and the history
    inputs whose window had no samples."""

    evaluation_time_utc: datetime
    previous_state: Mapping[str, str] | None = None
    empty_history_inputs: Sequence[str] | None = None


@dataclass(frozen=True)
class RulesDecisionResult:
    """What one decision of a module with several reached."""

    decision_id: str
    outcome_code: str
    rule_id: str | None
    title: str | None
    proposal: RulesProposal | None
    reason: str | None = None
    reason_code: str | None = None
    group: RulesGroupResult | None = None


@dataclass(frozen=True)
class RulesRunResult:
    """What one run did. calculations are the number calculations by id; conditions the yes or no ones."""

    outcome_code: str
    rule_id: str | None
    title: str | None
    proposal: RulesProposal | None
    calculations: Mapping[str, Num]
    trace: Sequence[RulesTraceStep]
    reason: str | None = None
    reason_code: str | None = None
    audits: Sequence[RulesAuditResult] | None = None
    alarm_intents: Sequence[RulesAlarmIntent] | None = None
    state: Mapping[str, str] | None = None
    group: RulesGroupResult | None = None
    decisions: Sequence[RulesDecisionResult] | None = None
    conditions: Mapping[str, bool] | None = None


# --------------------------------------------------------------------------------------------------------------------
# The run
# --------------------------------------------------------------------------------------------------------------------


@dataclass(frozen=True)
class _Decided:
    outcome_code: str
    rule: RulesProgramRule | None
    proposal: RulesProposal | None
    reason: str | None
    reason_code: str | None
    alarms: Sequence[RulesAlarmIntent]
    updates: Mapping[str, str]
    group: RulesGroupResult | None


@dataclass(frozen=True)
class _AuditFailure:
    id: str
    outcome_code: str
    reason: str
    reason_code: str | None
    alarms: Sequence[RulesAlarmIntent]


@dataclass(frozen=True)
class _Resolved:
    requested: Num
    value: Num
    limited: bool
    changed: bool


@dataclass(frozen=True)
class _GroupDecision:
    result: RulesGroupResult | None
    failed: RulesProgramInvariant | None
    hold_reason: str | None


class RulesRuntime:
    """Runs a rules program. Pure: no I/O, no clock, no randomness."""

    MAXIMUM_REASON_LENGTH = 500
    MAXIMUM_STATE_VALUE_LENGTH = 256
    AUDIT_ELEMENT_MISSING = "AUDIT_ELEMENT_MISSING"
    HISTORY_WINDOW_EMPTY = "HISTORY_WINDOW_EMPTY"
    ONCE_PER_PREFIX = "oncePer:"
    NO_MATCH_OUTCOME = "NO_RULE_MATCHED"
    DECISIONS_OUTCOME = "DECISIONS_EVALUATED"
    SETTING_OUT_OF_RANGE = "RULES_SETTING_OUT_OF_RANGE"
    CONSTRAINT_VIOLATED = "RULES_CONSTRAINT_VIOLATED"

    @staticmethod
    def run(program: RulesProgram, inputs: Mapping[str, RuleValue], settings: Mapping[str, RuleValue],
            context: RulesRunContext | None = None) -> RulesRunResult:
        """Runs the program with typed values. An optional input with no value is left out of the inputs; a setting
        not chosen keeps its default; a bool setting may be chosen as a boolean or as 0 or 1."""
        trace: list[RulesTraceStep] = []
        calculated: dict[str, Num] = {}
        conditions: dict[str, bool] = {}
        values: dict[str, RuleValue] = {}
        scope = RuleValues(values, program.tables_by_id())
        for name, value in inputs.items():
            values[name] = value
            trace.append(RulesTraceStep("input", name, str(value)))

        setting_values = RulesRuntime._setting_values(program.settings, settings, trace)
        values.update(setting_values)

        setting_scope = RuleValues(setting_values)
        for constraint in program.constraints or []:
            if not constraint.evaluate(setting_scope).boolean:
                raise RuleExpressionException(RulesRuntime.CONSTRAINT_VIOLATED,
                                              f"The settings do not satisfy '{constraint.text}'.")

        previous: Mapping[str, str] = (context.previous_state if context is not None else None) or {}
        for item in program.state or []:
            stored = previous.get(item.name)
            if stored is None:
                continue
            value = RulesRuntime._parse_state(item, stored)
            values[RuleValues.previous_key(item.name)] = value
            trace.append(RulesTraceStep("state", item.name, "previous " + str(value)))

        empty = context.empty_history_inputs if context is not None else None
        if empty:
            for name in empty:
                trace.append(RulesTraceStep("history", name, "no samples in the window"))
            names = ", ".join(empty)
            return RulesRunResult(
                RulesRuntime.HISTORY_WINDOW_EMPTY, None, None, None, calculated, trace,
                f"The history window of {names} had no samples, so no rule was evaluated and nothing is proposed.",
                None, None, RulesRuntime._intents(program, []), RulesRuntime._carry(program, previous, {}))

        audits, failed = RulesRuntime._run_audits(program, scope, trace)
        if failed is not None:
            return RulesRunResult(failed.outcome_code, failed.id, None, None, calculated, trace, failed.reason,
                                  failed.reason_code, audits, RulesRuntime._intents(program, failed.alarms),
                                  RulesRuntime._carry(program, previous, {}))

        for calculation in program.calculations:
            result = calculation.formula.evaluate(scope)
            values[calculation.id] = result
            if calculation.is_condition:
                conditions[calculation.id] = result.boolean
            else:
                calculated[calculation.id] = result.number
            trace.append(RulesTraceStep("calculation", calculation.id, str(result)))

        if program.decisions is not None:
            # Each decision reaches its own outcome over the same values; what they change is merged.
            results: list[RulesDecisionResult] = []
            alarms: list[RulesAlarmIntent] = []
            updates: dict[str, str] = {}
            for item in program.decisions:
                trace.append(RulesTraceStep("decision", item.id, "evaluating"))
                decided = RulesRuntime._decide(program.rules_of(item.id), scope, context, previous, trace)
                rule = decided.rule
                title = None if rule is None else (rule.title if rule.title is not None else item.title)
                results.append(RulesDecisionResult(item.id, decided.outcome_code, None if rule is None else rule.id, title,
                                                   decided.proposal, decided.reason, decided.reason_code, decided.group))
                trace.append(RulesTraceStep("decision", item.id, decided.outcome_code))
                alarms.extend(decided.alarms)
                updates.update(decided.updates)
            return RulesRunResult(RulesRuntime.DECISIONS_OUTCOME, None, None, None, calculated, trace, None, None, audits,
                                  RulesRuntime._intents(program, alarms), RulesRuntime._carry(program, previous, updates),
                                  None, results, conditions)

        single = RulesRuntime._decide(program.rules, scope, context, previous, trace)
        rule = single.rule
        return RulesRunResult(single.outcome_code, None if rule is None else rule.id, None if rule is None else rule.title,
                              single.proposal, calculated, trace, single.reason, single.reason_code, audits,
                              RulesRuntime._intents(program, single.alarms),
                              RulesRuntime._carry(program, previous, single.updates), single.group, None, conditions)

    @staticmethod
    def setting_values(settings: Sequence[RulesProgramSetting], chosen: Mapping[str, RuleValue]) -> dict[str, RuleValue]:
        """The value of every setting for a run: the one chosen, or the default."""
        return RulesRuntime._setting_values(settings, chosen, None)

    @staticmethod
    def _decide(rules: Iterable[RulesProgramRule], values: RuleValues, context: RulesRunContext | None,
                previous: Mapping[str, str], trace: list[RulesTraceStep]) -> _Decided:
        for rule in rules:
            matched = rule.when.evaluate(values).boolean
            trace.append(RulesTraceStep("rule", rule.id, "matched" if matched else "not matched"))
            if not matched:
                continue
            updates: dict[str, str] = {}
            if rule.once_per is not None:
                if context is None:
                    raise RuleExpressionException(
                        "RULES_STATE_CONTEXT_REQUIRED",
                        f"Rule '{rule.id}' runs once per day, so the run needs the time it is evaluated.")
                today = _utc(context.evaluation_time_utc).strftime("%Y-%m-%d")
                if previous.get(RulesRuntime.ONCE_PER_PREFIX + rule.id) == today:
                    trace.append(RulesTraceStep("guard", rule.id, "skipped, it already decided on " + today + " (UTC)"))
                    continue
                updates[RulesRuntime.ONCE_PER_PREFIX + rule.id] = today

            reason = RuleTemplate.render(rule.reason, values.all, RulesRuntime.MAXIMUM_REASON_LENGTH)
            proposal = (RulesRuntime._propose(rule.recommend, reason, rule.reason_code, values, trace)
                        if rule.recommend is not None else None)
            decision = RulesRuntime._decide_group(rule, rule.group, values, trace) if rule.group is not None else None
            if decision is not None and decision.failed is not None:
                breach = decision.failed
                return _Decided(breach.outcome_code, rule, None, decision.hold_reason, breach.reason_code, [], {},
                                decision.result)

            for update in rule.set or []:
                stored = RulesRuntime._format_state(update.value.evaluate(values))
                updates[update.name] = stored
                trace.append(RulesTraceStep("state", update.name, "set " + stored))

            alarms = [RulesAlarmIntent(rule.alarm.id, rule.alarm.action, "rule:" + rule.id)] if rule.alarm else []
            return _Decided(rule.outcome_code, rule, proposal, reason, rule.reason_code, alarms, updates,
                            None if decision is None else decision.result)

        return _Decided(RulesRuntime.NO_MATCH_OUTCOME, None, None, None, None, [], {}, None)

    @staticmethod
    def _run_audits(program: RulesProgram, values: RuleValues,
                    trace: list[RulesTraceStep]) -> tuple[list[RulesAuditResult], _AuditFailure | None]:
        results: list[RulesAuditResult] = []
        failures: list[tuple[RulesProgramAudit, RulesAuditResult]] = []
        for audit in program.audits or []:
            result = RulesRuntime._formula_audit(audit, values) if audit.is_formula \
                else RulesRuntime._listed_audit(audit, values)
            results.append(result)
            if result.passed:
                detail = "passed"
            else:
                detail = ""
                if result.missing:
                    detail += "no value for " + ", ".join(result.missing) + ("; " if result.mismatched else "")
                if result.mismatched:
                    detail += ", ".join(result.mismatched) + " not " + (audit.expected or "")
                if audit.is_formula and not result.missing:
                    detail += "not true: " + audit.check.text
            trace.append(RulesTraceStep("audit", audit.id, detail))
            if result.passed:
                continue
            failures.append((audit, result))
            if not program.report_all_audits:
                break

        if not failures:
            return results, None
        reason = " ".join(RulesRuntime._audit_reason(audit, result, values) for audit, result in failures)
        first_audit, first_result = failures[0]
        return results, _AuditFailure(
            first_audit.id, first_audit.on_fail.outcome_code,
            _utf16_cut(reason, RulesRuntime.MAXIMUM_REASON_LENGTH),
            RulesRuntime.AUDIT_ELEMENT_MISSING if first_result.missing else first_audit.on_fail.reason_code,
            [RulesAlarmIntent(audit.on_fail.alarm.id, audit.on_fail.alarm.action, "audit:" + audit.id)
             for audit, _ in failures if audit.on_fail.alarm is not None])

    @staticmethod
    def _listed_audit(audit: RulesProgramAudit, values: RuleValues) -> RulesAuditResult:
        elements = audit.elements or []
        expected = audit.expected or ""
        missing = [name for name in elements if not values.has(name)]
        mismatched = [name for name in elements
                      if name in values.all and not RulesRuntime._matches_expected(values.all[name], expected)]
        return RulesAuditResult(audit.id, not missing and not mismatched, missing, mismatched)

    @staticmethod
    def _formula_audit(audit: RulesProgramAudit, values: RuleValues) -> RulesAuditResult:
        # A value the check reads without testing hasValue first, and that the run lacks, fails it as missing.
        try:
            return RulesAuditResult(audit.id, audit.check.evaluate(values).boolean, [], [])
        except RuleExpressionException as error:
            if error.code == RuleValues.MISSING_VALUE_CODE and error.value_name is not None:
                return RulesAuditResult(audit.id, False, [error.value_name], [])
            raise

    @staticmethod
    def _matches_expected(value: RuleValue, expected: str) -> bool:
        if value.kind == RuleValueKind.NUMBER:
            number = _parse_number(expected)
            return number is not None and value.number == number
        if value.kind == RuleValueKind.TEXT:
            return value.text == expected
        return False

    @staticmethod
    def _audit_reason(audit: RulesProgramAudit, result: RulesAuditResult, values: RuleValues) -> str:
        if result.missing:
            return f"Audit {audit.id}: no value for {', '.join(result.missing)}."
        named = dict(values.all)
        named["Audit"] = RuleValue.of_text(audit.id)
        if audit.is_formula:
            named["Check"] = RuleValue.of_text(audit.check.text)
            template = audit.on_fail.reason if audit.on_fail.reason is not None \
                else "Audit {Audit} failed: {Check} is not true."
            return RuleTemplate.render(template, named, RulesRuntime.MAXIMUM_REASON_LENGTH)
        named["Elements"] = RuleValue.of_text(", ".join(audit.elements or []))
        named["Failed"] = RuleValue.of_text(", ".join(result.mismatched))
        named["Expected"] = RuleValue.of_text(audit.expected or "")
        template = audit.on_fail.reason if audit.on_fail.reason is not None \
            else "Audit {Audit} failed: {Failed} must be {Expected}."
        return RuleTemplate.render(template, named, RulesRuntime.MAXIMUM_REASON_LENGTH)

    @staticmethod
    def _intents(program: RulesProgram, requested: Sequence[RulesAlarmIntent]) -> list[RulesAlarmIntent]:
        intents: list[RulesAlarmIntent] = []
        seen: set[tuple[str, str]] = set()
        for intent in requested:
            if (intent.id, intent.action) not in seen:
                seen.add((intent.id, intent.action))
                intents.append(intent)
        for alarm in program.clear_alarms or []:
            if not any(intent.id == alarm for intent in intents):
                intents.append(RulesAlarmIntent(alarm, RulesProgramAlarm.CLEAR_ACTION, "clearAlarms"))
        return intents

    @staticmethod
    def _carry(program: RulesProgram, previous: Mapping[str, str], updates: Mapping[str, str]) -> dict[str, str]:
        state: dict[str, str] = {}
        keys = [item.name for item in program.state or []] + \
               [RulesRuntime.ONCE_PER_PREFIX + rule.id for rule in program.rules if rule.once_per is not None]
        for key in keys:
            if key in previous:
                state[key] = previous[key]
        state.update(updates)
        return state

    @staticmethod
    def _parse_state(item: RulesProgramState, stored: str) -> RuleValue:
        if item.kind == RulesProgramState.NUMBER_KIND:
            number = _parse_number(stored)
            if number is not None:
                return RuleValue.of_number(number)
        elif item.kind == RulesProgramState.BOOL_KIND:
            if stored in ("true", "false"):
                return RuleValue.of_boolean(stored == "true")
        elif item.kind == RulesProgramState.TEXT_KIND:
            if _utf16_length(stored) <= RulesRuntime.MAXIMUM_STATE_VALUE_LENGTH:
                return RuleValue.of_text(stored)
        raise RuleExpressionException(
            "RULES_STATE_INVALID", f"The stored value of '{item.name}' is not a valid {item.kind}, so the run cannot trust it.")

    @staticmethod
    def _format_state(value: RuleValue) -> str:
        if value.kind == RuleValueKind.TEXT and _utf16_length(value.text) > RulesRuntime.MAXIMUM_STATE_VALUE_LENGTH:
            raise RuleExpressionException("RULES_STATE_INVALID", "A state value is at most 256 characters.")
        return str(value)

    @staticmethod
    def _setting_values(parameters: Sequence[RulesProgramSetting], settings: Mapping[str, RuleValue],
                        trace: list[RulesTraceStep] | None) -> dict[str, RuleValue]:
        values: dict[str, RuleValue] = {}
        for parameter in parameters:
            if parameter.optional and parameter.id not in settings:
                continue
            if parameter.kind == RulesProgramSetting.BOOL_KIND:
                value = RulesRuntime._bool_setting(parameter, settings)
            elif parameter.kind == RulesProgramSetting.ENUM_KIND:
                value = RulesRuntime._enum_setting(parameter, settings)
            else:
                value = RulesRuntime._number_setting(parameter, settings)
            values[parameter.id] = value
            if trace is not None:
                trace.append(RulesTraceStep("setting", parameter.id, str(value)))
        return values

    @staticmethod
    def _number_setting(parameter: RulesProgramSetting, settings: Mapping[str, RuleValue]) -> RuleValue:
        value = parameter.default if parameter.default is not None else _ZERO
        chosen = settings.get(parameter.id)
        if chosen is not None:
            if chosen.kind != RuleValueKind.NUMBER:
                raise RulesRuntime._out_of_range(parameter)
            value = chosen.number
        if (parameter.minimum is not None and value < parameter.minimum) or \
                (parameter.maximum is not None and value > parameter.maximum):
            raise RulesRuntime._out_of_range(parameter)
        return RuleValue.of_number(value)

    @staticmethod
    def _bool_setting(parameter: RulesProgramSetting, settings: Mapping[str, RuleValue]) -> RuleValue:
        chosen = settings.get(parameter.id)
        if chosen is None:
            return RuleValue.of_boolean(parameter.default is not None and parameter.default != 0)
        if chosen.kind == RuleValueKind.BOOLEAN:
            return chosen
        if chosen.kind == RuleValueKind.NUMBER and chosen.number in (0, 1):
            return RuleValue.of_boolean(chosen.number == 1)
        raise RulesRuntime._out_of_range(parameter)

    @staticmethod
    def _enum_setting(parameter: RulesProgramSetting, settings: Mapping[str, RuleValue]) -> RuleValue:
        allowed = list(parameter.values or [])
        chosen = settings.get(parameter.id)
        if chosen is not None:
            text = chosen.text if chosen.kind == RuleValueKind.TEXT else None
        else:
            text = parameter.default_value if parameter.default_value is not None else (allowed[0] if allowed else None)
        if text is not None and text in allowed:
            return RuleValue.of_text(text)
        raise RulesRuntime._out_of_range(parameter)

    @staticmethod
    def _out_of_range(parameter: RulesProgramSetting) -> RuleExpressionException:
        return RuleExpressionException(RulesRuntime.SETTING_OUT_OF_RANGE, f"'{parameter.id}' is outside its allowed range.")

    @staticmethod
    def _propose(recommend: RulesProgramRecommendation, reason: str, reason_code: str | None, values: RuleValues,
                 trace: list[RulesTraceStep]) -> RulesProposal | None:
        resolved = RulesRuntime._resolve(recommend, values, trace)
        if not resolved.changed:
            return None
        command = None if _blank(recommend.command) else _trim(recommend.command)
        return RulesProposal(recommend.setpoint, resolved.requested, resolved.value, recommend.unit, resolved.limited,
                             reason, command, reason_code)

    @staticmethod
    def _decide_group(rule: RulesProgramRule, group: RulesProgramGroup, values: RuleValues,
                      trace: list[RulesTraceStep]) -> _GroupDecision:
        members: list[RulesGroupMember] = []
        proposed: dict[str, RuleValue] = dict(values.all)
        for member in group.members:
            setpoint = _trim(member.setpoint)
            previous = RulesRuntime._named(values, member.current_value)
            resolved = RulesRuntime._resolve(member, values, trace)
            value = resolved.value if resolved.changed else previous
            proposed[setpoint] = RuleValue.of_number(value)
            command = None if _blank(member.command) else _trim(member.command)
            members.append(RulesGroupMember(setpoint, resolved.requested, value, previous, member.unit, resolved.limited,
                                            resolved.changed, command))

        if not any(member.changed for member in members):
            trace.append(RulesTraceStep("group", rule.id, "every setpoint already holds its value, so no change is proposed"))
            return _GroupDecision(None, None, None)

        failed: RulesProgramInvariant | None = None
        proposed_values = RuleValues(proposed, values.tables)
        for invariant in group.invariants or []:
            holds = invariant.condition.evaluate(proposed_values).boolean
            trace.append(RulesTraceStep("invariant", invariant.id, "holds" if holds else "violated"))
            if not holds and failed is None:
                failed = invariant

        if failed is not None:
            trace.append(RulesTraceStep("group", rule.id, "held, " + failed.id + " is not met"))
            return _GroupDecision(
                RulesGroupResult(rule.id, RulesGroupResult.HELD_STATUS, members, [], failed.id), failed,
                RuleTemplate.render(failed.reason, proposed, RulesRuntime.MAXIMUM_REASON_LENGTH))

        changed = [member for member in members if member.changed]
        trace.append(RulesTraceStep("group", rule.id,
                                    f"proposed {len(changed)} of {len(members)} setpoints together"))
        rollback = [RulesRollbackStep(member.setpoint, member.previous_value, member.unit) for member in reversed(changed)]
        return _GroupDecision(RulesGroupResult(rule.id, RulesGroupResult.PROPOSED_STATUS, members, rollback, None),
                              None, None)

    @staticmethod
    def _resolve(recommend: RulesProgramRecommendation, values: RuleValues, trace: list[RulesTraceStep]) -> _Resolved:
        requested = recommend.value.evaluate(values).number
        value = requested
        maximum_change = RulesRuntime._limit(recommend.maximum_change_from, recommend.maximum_change, values)
        has_current = not _blank(recommend.current_value)
        if has_current and maximum_change is not None:
            if maximum_change <= 0:
                raise RuleExpressionException("RULES_LIMIT_INVALID", "The largest change must be above zero.")
            current = RulesRuntime._named(values, recommend.current_value)
            value = _math_min(_math_max(value, current - maximum_change), current + maximum_change)

        minimum = RulesRuntime._limit(recommend.minimum_from, recommend.minimum, values)
        maximum = RulesRuntime._limit(recommend.maximum_from, recommend.maximum, values)
        if minimum is not None and maximum is not None and minimum > maximum:
            raise RuleExpressionException("RULES_LIMIT_INVALID", "The minimum limit is above the maximum limit.")
        if minimum is not None:
            value = _math_max(value, minimum)
        if maximum is not None:
            value = _math_min(value, maximum)
        increment = recommend.increment
        if increment is not None:
            value = RuleMath.round(value / increment) * increment
            # Rounding must not carry the value back outside the limits.
            if minimum is not None and value < minimum:
                value = RuleMath._integral(minimum / increment, ROUND_CEILING) * increment
            if maximum is not None and value > maximum:
                value = RuleMath._integral(maximum / increment, ROUND_FLOOR) * increment

        # The largest change is a safety limit: a limit outside it must not push the value past it.
        if has_current and maximum_change is not None and \
                abs(value - RulesRuntime._named(values, recommend.current_value)) > maximum_change:
            trace.append(RulesTraceStep("setpoint", recommend.setpoint,
                                        "the limits and the largest change cannot both hold, so no change is proposed"))
            return _Resolved(requested, value, value != requested, False)
        limited = value != requested
        trace.append(RulesTraceStep("limit", recommend.setpoint, "held to the limits" if limited else "within the limits"))
        deadband = recommend.deadband
        if deadband is not None and abs(value - RulesRuntime._named(values, recommend.current_value)) < deadband:
            trace.append(RulesTraceStep("setpoint", recommend.setpoint,
                                        "within the deadband of " + str(deadband) + ", no change proposed"))
            return _Resolved(requested, value, limited, False)

        if has_current and RulesRuntime._named(values, recommend.current_value) == value:
            trace.append(RulesTraceStep("setpoint", recommend.setpoint, "already at " + str(value) + ", no change proposed"))
            return _Resolved(requested, value, limited, False)

        return _Resolved(requested, value, limited, True)

    @staticmethod
    def _limit(name: str | None, fixed: Num | None, values: RuleValues) -> Num | None:
        return fixed if _blank(name) else RulesRuntime._named(values, name)

    @staticmethod
    def _named(values: RuleValues, name: str | None) -> Num:
        found = values.all.get(name) if name is not None else None
        if found is None:
            raise RuleExpressionException("RULES_VALUE_MISSING", f"'{name}' has no value in this run.")
        return found.number


def _utc(moment: datetime) -> datetime:
    return moment.astimezone(timezone.utc)


# --------------------------------------------------------------------------------------------------------------------
# The module host
# --------------------------------------------------------------------------------------------------------------------


@dataclass(frozen=True)
class LogicModuleIdentity:
    module_id: str
    version: str


@dataclass(frozen=True)
class RulesModuleInput:
    """An input a rules module reads, as its manifest declares it: the requirement it is bound by, the name formulas read
    it by, whether a run may go without it, and for an enum input the text values it may take."""

    CURRENT_ACCESS = "Current"
    HISTORY_ACCESS = "History"

    requirement_id: str
    name: str
    access: str = "Current"
    required: bool = True
    values: Sequence[str] | None = None

    @property
    def is_enum(self) -> bool:
        return self.values is not None


@dataclass(frozen=True)
class RulesModuleShape:
    """What a rules module is beside its program: who it is, the one asset role it runs on, the inputs it reads and the
    unit of each calculation it reports as a result."""

    identity: LogicModuleIdentity
    asset_role: str
    inputs: Sequence[RulesModuleInput]
    program: RulesProgram
    calculation_units: Mapping[str, str] | None = None


class RulesModuleException(Exception):
    """A run of a rules module that could not be made, with the code the host records it under."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.message = message


@dataclass(frozen=True)
class _Asset:
    role: str
    asset_id: uuid.UUID
    parameter_overrides_json: str | None


@dataclass(frozen=True)
class _Input:
    requirement_id: str
    asset_id: uuid.UUID
    value: Num
    text: str | None


@dataclass(frozen=True)
class _Context:
    identity: Any
    evaluation_time_utc: datetime
    parameters_json: str | None
    assets: Sequence[_Asset]
    inputs: Sequence[_Input]
    previous_state: Mapping[str, str] | None


_TIME = re.compile(r"(\d{4})-(\d{2})-(\d{2})[Tt ](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d+))?)?(?:([Zz])|([+-])(\d{2}):?(\d{2}))")


def _time(text: str) -> datetime:
    match = _TIME.fullmatch(text)
    if match is None:
        raise ValueError("A time must be ISO 8601 with its offset from UTC.")
    year, month, day, hour, minute, second, fraction, zulu, sign, offset_hours, offset_minutes = match.groups()
    offset = timedelta(0) if zulu else timedelta(hours=int(offset_hours), minutes=int(offset_minutes))
    if sign == "-":
        offset = -offset
    micro = int((fraction or "0")[:6].ljust(6, "0"))
    return datetime(int(year), int(month), int(day), int(hour), int(minute), int(second or 0), micro,
                    tzinfo=timezone(offset))


def _number(value: Any) -> Num:
    if isinstance(value, bool):
        raise TypeError("A number was expected.")
    if isinstance(value, float):
        # A host that read the context without loads() gives floats; each is read as the shortest text that gives it.
        return Num(Decimal(repr(value)))
    if isinstance(value, (int, Decimal)):
        return Num(value)
    raise TypeError("A number was expected.")


def _string(value: Any, nullable: bool = False) -> str | None:
    if value is None and nullable:
        return None
    if not isinstance(value, str):
        raise TypeError("Text was expected.")
    return value


def _read_context(context: Mapping[str, Any]) -> _Context:
    assets = [_Asset(_string(item["role"]), uuid.UUID(_string(item["assetId"])),
                     _string(item.get("parameterOverridesJson"), True)) for item in context["assets"]]
    inputs = [_Input(_string(item["requirementId"]), uuid.UUID(_string(item["assetId"])), _number(item["value"]),
                     _string(item.get("text"), True)) for item in (context.get("inputs") or [])]
    previous = context.get("previousState")
    if previous is not None:
        if not isinstance(previous, Mapping) or not all(isinstance(k, str) and isinstance(v, str)
                                                        for k, v in previous.items()):
            raise TypeError("The previous state maps names to text.")
        previous = dict(previous)
    return _Context(context["moduleIdentity"], _time(_string(context["evaluationTimeUtc"])),
                    _string(context.get("parametersJson"), True), assets, inputs, previous)


def _failed(code: str) -> dict[str, Any]:
    return {"outcomeCode": code, "engineeringResults": [], "recommendations": [], "controlIntents": [],
            "stateUpdates": {}, "failureCode": code, "alarmIntents": None, "actionGroups": None, "decisions": None,
            "rule": None}


class _Pairs(dict):
    duplicate = False


def _pairs(items: list[tuple[str, Any]]) -> _Pairs:
    pairs = _Pairs(items)
    pairs.duplicate = len(pairs) != len(items)
    return pairs


def _reject_constant(name: str) -> Any:
    raise ValueError(f"{name} is not JSON.")


class RulesModuleHost:
    """Runs a rules module for one asset: reads its inputs and its settings (the configured parameters, then the
    asset's own), runs the program, and turns the run into the module result, a JSON-shaped dict."""

    CONTEXT_INVALID = "MODULE_DECLARATIVE_CONTEXT_INVALID"
    INPUT_UNAVAILABLE = "MODULE_DECLARATIVE_INPUT_UNAVAILABLE"
    INPUT_SHAPE_UNSUPPORTED = "EXECUTION_INPUT_SHAPE_UNSUPPORTED"
    INPUT_ENUM_VALUE_UNKNOWN = "EXECUTION_INPUT_ENUM_VALUE_UNKNOWN"
    SETTINGS_INVALID = "CONFIGURED_LOGIC_PARAMETERS_INVALID"
    EVALUATION_FAILED = "MODULE_RULES_EVALUATION_FAILED"

    @staticmethod
    def execute(shape: RulesModuleShape, context: Mapping[str, Any]) -> dict[str, Any]:
        """Runs the module on the JSON-shaped context and returns its result. A run that cannot be made returns a
        result with its failure code; nothing else leaves the module."""
        try:
            run = RulesModuleHost.run(shape, context)
            return RulesModuleHost.result(shape, run, uuid.UUID(_string(context["assets"][0]["assetId"])))
        except RulesModuleException as failure:
            return _failed(failure.code)

    @staticmethod
    def run(shape: RulesModuleShape, context: Mapping[str, Any]) -> RulesRunResult:
        """Reads the run's inputs, settings and previous state and runs the program. A required history input the host
        left out had no samples in its window: the run is held with a named outcome. An optional input left out has
        no value, so only hasValue may read it."""
        try:
            read = _read_context(context)
        except (KeyError, IndexError, TypeError, ValueError, AttributeError, RuleExpressionException) as error:
            raise RulesModuleException(RulesModuleHost.CONTEXT_INVALID,
                                       "The execution context is not a valid context.") from error
        identity = shape.identity
        if read.identity != {"moduleId": identity.module_id, "version": identity.version} or len(read.assets) != 1 or \
                read.assets[0].asset_id.int == 0 or not _same_ignoring_case(read.assets[0].role, shape.asset_role):
            raise RulesModuleException(RulesModuleHost.CONTEXT_INVALID,
                                       "The execution does not match the reviewed asset role and module identity.")
        asset = read.assets[0]

        values: dict[str, RuleValue] = {}
        empty_history: list[str] = []
        for declared in shape.inputs:
            matches = [item for item in read.inputs if item.asset_id == asset.asset_id
                       and _same_ignoring_case(item.requirement_id, declared.requirement_id)]
            if not matches and not declared.required:
                continue
            if not matches and declared.access == RulesModuleInput.HISTORY_ACCESS:
                empty_history.append(declared.name)
                continue
            if len(matches) != 1:
                raise RulesModuleException(RulesModuleHost.INPUT_UNAVAILABLE, "A required input is unavailable.")
            values[declared.name] = RulesModuleHost._input_value(matches[0], declared)

        settings: dict[str, RuleValue] = {}
        for text in (read.parameters_json, asset.parameter_overrides_json):
            RulesModuleHost._read_settings(shape.program.settings, text, settings)

        try:
            return RulesRuntime.run(shape.program, values, settings,
                                    RulesRunContext(read.evaluation_time_utc, read.previous_state, empty_history))
        except RuleExpressionException as error:
            code = RulesModuleHost.SETTINGS_INVALID \
                if error.code in (RulesRuntime.SETTING_OUT_OF_RANGE, RulesRuntime.CONSTRAINT_VIOLATED) \
                else RulesModuleHost.EVALUATION_FAILED
            raise RulesModuleException(code, error.message) from error

    @staticmethod
    def result(shape: RulesModuleShape, run: RulesRunResult, asset_id: uuid.UUID) -> dict[str, Any]:
        """The module result of a run on one asset, as the JSON-shaped dict the SDK's result serializes to."""
        asset = str(asset_id)
        units = shape.calculation_units or {}
        results = [{"id": name, "assetId": asset, "quantity": name, "value": value, "unit": units[name]}
                   for name, value in run.calculations.items() if name in units]
        if run.decisions is not None:
            decided = [(item.outcome_code, item.title or item.rule_id or item.decision_id, item.proposal, item.group,
                        item.reason, item.reason_code) for item in run.decisions]
        else:
            decided = [(run.outcome_code, run.title or run.rule_id or run.outcome_code, run.proposal, run.group,
                        run.reason, run.reason_code)]
        control: list[dict[str, Any]] = []
        recommendations: list[dict[str, Any]] = []
        groups: list[dict[str, Any]] = []
        for outcome, title, proposal, group, reason, reason_code in decided:
            proposed = group if group is not None and group.status == RulesGroupResult.PROPOSED_STATUS else None
            members = proposed.members if proposed is not None else []
            if proposal is not None and proposal.command is not None:
                control.append(_control(outcome, asset, proposal.command, proposal.setpoint, proposal.suggested_value,
                                        proposal.unit))
            else:
                control.extend(_control(outcome, asset, member.command, member.setpoint, member.suggested_value,
                                        member.unit) for member in members if member.changed and member.command)
            if proposal is not None and proposal.command is None:
                recommendations.append(_recommendation(outcome, asset, title, proposal.reason, proposal.setpoint,
                                                       proposal.suggested_value, proposal.unit))
            else:
                recommendations.extend(
                    _recommendation(outcome, asset, title, reason if reason is not None else title, member.setpoint,
                                    member.suggested_value, member.unit)
                    for member in members if member.changed and member.command is None)
            if group is not None:
                groups.append({
                    "groupId": group.rule_id, "status": group.status, "reason": reason, "reasonCode": reason_code,
                    "members": [{"setpoint": member.setpoint, "suggestedValue": member.suggested_value,
                                 "previousValue": member.previous_value, "unit": member.unit, "changed": member.changed}
                                for member in group.members],
                    "rollback": [{"setpoint": step.setpoint, "value": step.value, "unit": step.unit}
                                 for step in group.rollback],
                    "failedInvariant": group.failed_invariant})
        return {
            "outcomeCode": run.outcome_code,
            "engineeringResults": results,
            "recommendations": recommendations,
            "controlIntents": control,
            "stateUpdates": dict(run.state or {}),
            "failureCode": None,
            "alarmIntents": [{"alarmId": intent.id, "action": intent.action, "source": intent.source}
                             for intent in run.alarm_intents] if run.alarm_intents else None,
            "actionGroups": groups or None,
            "decisions": [{"decisionId": item.decision_id, "outcomeCode": item.outcome_code, "ruleId": item.rule_id,
                           "reason": item.reason, "reasonCode": item.reason_code, "title": item.title}
                          for item in run.decisions] if run.decisions is not None else None,
            # The rule that decided a module that makes one decision, in the author's words (gap 64).
            "rule": {"ruleId": run.rule_id, "title": run.title, "reason": run.reason, "reasonCode": run.reason_code}
            if run.decisions is None else None,
        }

    @staticmethod
    def _read_settings(declared: Sequence[RulesProgramSetting], text: str | None, settings: dict[str, RuleValue]) -> None:
        try:
            root = json.loads(text if text is not None else "", parse_float=Decimal, parse_int=Decimal,
                              parse_constant=_reject_constant, object_pairs_hook=_pairs)
        except (ValueError, TypeError, RecursionError):
            raise RulesModuleException(RulesModuleHost.SETTINGS_INVALID, "The settings are not a JSON object.") from None
        if not isinstance(root, dict):
            raise RulesModuleException(RulesModuleHost.SETTINGS_INVALID, "The settings are not a JSON object.")
        if root.duplicate:
            raise RulesModuleException(RulesModuleHost.SETTINGS_INVALID, "The settings contain duplicate names.")
        for setting in declared:
            if setting.id not in root:
                continue
            value = root[setting.id]
            if setting.kind == RulesProgramSetting.BOOL_KIND and isinstance(value, bool):
                settings[setting.id] = RuleValue.of_boolean(value)
            elif setting.kind == RulesProgramSetting.ENUM_KIND and isinstance(value, str):
                settings[setting.id] = RuleValue.of_text(value)
            elif setting.kind == RulesProgramSetting.NUMBER_KIND and isinstance(value, Decimal):
                try:
                    settings[setting.id] = RuleValue.of_number(value)
                except RuleExpressionException:
                    raise RulesModuleException(RulesModuleHost.SETTINGS_INVALID,
                                               "A setting is outside the supported range.") from None
            else:
                raise RulesModuleException(RulesModuleHost.SETTINGS_INVALID, "A setting is outside the supported range.")

    @staticmethod
    def _input_value(item: _Input, declared: RulesModuleInput) -> RuleValue:
        if not declared.is_enum:
            if item.text is not None:
                raise RulesModuleException(RulesModuleHost.INPUT_SHAPE_UNSUPPORTED, "A number input was given text.")
            return RuleValue.of_number(item.value)
        if item.text is not None and item.text in declared.values:
            return RuleValue.of_text(item.text)
        raise RulesModuleException(RulesModuleHost.INPUT_ENUM_VALUE_UNKNOWN,
                                   "An enum input was not one of its declared values.")


def _control(code: str, asset: str, command: str, setpoint: str, value: Num, unit: str | None) -> dict[str, Any]:
    return {"code": code, "assetId": asset, "command": command, "quantity": setpoint, "requestedValue": value,
            "unit": unit, "reasonCode": code}


def _recommendation(code: str, asset: str, title: str, detail: str, setpoint: str, value: Num,
                    unit: str | None) -> dict[str, Any]:
    return {"code": code, "assetId": asset, "title": title, "detail": detail, "quantity": setpoint,
            "suggestedValue": value, "unit": unit}


# --------------------------------------------------------------------------------------------------------------------
# JSON
# --------------------------------------------------------------------------------------------------------------------


def loads(text: str) -> Any:
    """Reads JSON with every number as an exact Decimal, the way a module's context should be read."""
    return json.loads(text, parse_float=Decimal, parse_int=Decimal, parse_constant=_reject_constant)


def dumps(value: Any, indent: int | None = None) -> str:
    """Writes a result as JSON, each number written exactly as .NET writes the decimal (70.0 stays 70.0)."""
    parts: list[str] = []
    _write(value, parts, indent, 0)
    return "".join(parts)


def _write(value: Any, parts: list[str], indent: int | None, depth: int) -> None:
    if value is None or isinstance(value, (bool, str)):
        parts.append(json.dumps(value))
    elif isinstance(value, Decimal):
        parts.append(str(Num(value)))
    elif isinstance(value, int):
        parts.append(str(value))
    elif isinstance(value, Mapping):
        _write_items([(json.dumps(str(key)) + ": ", item) for key, item in value.items()], "{", "}", parts, indent, depth)
    elif isinstance(value, (list, tuple)):
        _write_items([("", item) for item in value], "[", "]", parts, indent, depth)
    else:
        raise TypeError(f"{type(value).__name__} cannot be written as JSON.")


def _write_items(items: list[tuple[str, Any]], open_: str, close: str, parts: list[str], indent: int | None,
                 depth: int) -> None:
    if not items:
        parts.append(open_ + close)
        return
    parts.append(open_)
    for index, (prefix, item) in enumerate(items):
        if indent is not None:
            parts.append("\n" + " " * (indent * (depth + 1)))
        parts.append(prefix if indent is not None else prefix[:-1])
        _write(item, parts, indent, depth + 1)
        if index + 1 < len(items):
            parts.append(",")
    if indent is not None:
        parts.append("\n" + " " * (indent * depth))
    parts.append(close)
