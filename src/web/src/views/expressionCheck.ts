// Checks a rules expression as it is typed, with the same grammar and kind rules as the server's
// RuleExpressionParser and RuleEvaluator.Check, so the author sees the same refusal before saving.

export type ExpressionKind = 'number' | 'boolean' | 'text';

type ExpressionIssueCode =
  | 'char'
  | 'textOpen'
  | 'number'
  | 'ends'
  | 'unexpected'
  | 'bracket'
  | 'call'
  | 'chain'
  | 'unknownName'
  | 'unknownFunction'
  | 'unknownState'
  | 'arguments'
  | 'needs'
  | 'sameKind'
  | 'ifKind'
  | 'unknownTable'
  | 'unknownColumn'
  | 'tableKey'
  | 'tableValue';

export interface ExpressionIssue {
  code: ExpressionIssueCode;
  position: number;
  /** The word, function, kind or count the message names. */
  detail: string;
}

/**
 * Where a formula puts together two numbers in different units, such as % added to spm. Units are labels the author and
 * the provider give, not something a run converts, so this is a warning to check the formula, never a refusal.
 */
export interface UnitWarning {
  position: number;
  left: string;
  right: string;
}

export type ExpressionCheck =
  { kind: ExpressionKind; unit: string | null; warnings: UnitWarning[] } | { issue: ExpressionIssue };

/** A value as the checker sees it: its kind and its unit, or null when it has none or it can't be told. */
interface Typed {
  kind: ExpressionKind;
  unit: string | null;
}

const plain = (kind: ExpressionKind): Typed => ({ kind, unit: null });

/**
 * A lookup table as a formula reads it: its value columns, whether it is keyed by text, and the units of its key column
 * and of each value column that has one. lookup(Table, Column, key) is a number in the column's unit; inTable(Table, key)
 * is a yes or no.
 */
export interface ExpressionTable {
  columns: readonly string[];
  textKeys: boolean;
  keyUnit: string | null;
  units: ReadonlyMap<string, string>;
}

/** Minimum and maximum number of values each function takes; the server's table. */
const functionArity: Record<string, [number, number]> = {
  min: [2, 8],
  max: [2, 8],
  avg: [1, 8],
  abs: [1, 1],
  round: [1, 2],
  ceil: [1, 2],
  floor: [1, 2],
  clamp: [3, 3],
  if: [3, 3],
  lookup: [3, 3],
  intable: [2, 2],
};

export interface Token {
  type: 'number' | 'text' | 'name' | 'symbol' | 'end';
  text: string;
  position: number;
}

class Failure extends Error {
  constructor(readonly issue: ExpressionIssue) {
    super(issue.code);
  }
}

function fail(code: ExpressionIssueCode, position: number, detail = ''): never {
  throw new Failure({ code, position, detail });
}

/**
 * Splits an expression into tokens exactly as the server's RuleExpressionParser does. Leniently, text that the server
 * refuses still gives its tokens: an unknown character is passed over and an unclosed text value runs to the end, so
 * the names in a half-typed expression can still be found.
 */
export function tokenize(text: string, lenient = false): Token[] {
  const tokens: Token[] = [];
  let index = 0;
  while (index < text.length) {
    const c = text[index];
    if (/\s/.test(c)) {
      index++;
    } else if (/[0-9]/.test(c) || (c === '.' && /[0-9]/.test(text[index + 1] ?? ''))) {
      const start = index;
      while (index < text.length && /[0-9.]/.test(text[index])) index++;
      tokens.push({ type: 'number', text: text.slice(start, index), position: start });
    } else if (/[A-Za-z_]/.test(c)) {
      const start = index;
      while (index < text.length && /[A-Za-z0-9_]/.test(text[index])) index++;
      tokens.push({ type: 'name', text: text.slice(start, index), position: start });
    } else if (c === '"') {
      let close = text.indexOf('"', index + 1);
      if (close < 0) {
        if (!lenient) fail('textOpen', index);
        close = text.length;
      }
      tokens.push({ type: 'text', text: text.slice(index + 1, close), position: index });
      index = close + 1;
    } else {
      const two = text.slice(index, index + 2);
      if (['<=', '>=', '==', '!=', '&&', '||'].includes(two)) {
        tokens.push({ type: 'symbol', text: two, position: index });
        index += 2;
      } else if ('+-*/<>()!,'.includes(c)) {
        tokens.push({ type: 'symbol', text: c, position: index });
        index++;
      } else if (lenient) {
        index++;
      } else {
        fail('char', index, c);
      }
    }
  }
  tokens.push({ type: 'end', text: '', position: text.length });
  return tokens;
}

const comparisons = ['<', '<=', '>', '>=', '==', '!='];

class Checker {
  private index = 0;
  readonly warnings: UnitWarning[] = [];

  constructor(
    private readonly tokens: Token[],
    private readonly known: Map<string, ExpressionKind>,
    private readonly state: Map<string, ExpressionKind>,
    private readonly units: ReadonlyMap<string, string>,
    private readonly tables: ReadonlyMap<string, ExpressionTable> = new Map(),
  ) {}

  private get current() {
    return this.tokens[this.index];
  }

  private isSymbol(symbol: string) {
    return this.current.type === 'symbol' && this.current.text === symbol;
  }

  private isWord(word: string) {
    return this.current.type === 'name' && this.current.text.toLowerCase() === word;
  }

  private isComparison() {
    return this.current.type === 'symbol' && comparisons.includes(this.current.text);
  }

  private require(actual: ExpressionKind, expected: ExpressionKind, what: string, position: number) {
    if (actual !== expected) fail('needs', position, what + '|' + expected);
  }

  /** The unit two numbers share; two different units are a warning at `position`, and the left one is kept. */
  private together(left: string | null, right: string | null, position: number): string | null {
    if (left !== null && right !== null && left !== right) this.warnings.push({ position, left, right });
    return left ?? right;
  }

  finish(): Typed {
    const value = this.or();
    if (this.current.type !== 'end') fail('unexpected', this.current.position, this.current.text);
    return value;
  }

  private or(): Typed {
    let value = this.and();
    while (this.isWord('or') || this.isSymbol('||')) {
      const at = this.current;
      this.index++;
      const right = this.and();
      this.require(value.kind, 'boolean', at.text, at.position);
      this.require(right.kind, 'boolean', at.text, at.position);
      value = plain('boolean');
    }
    return value;
  }

  private and(): Typed {
    let value = this.not();
    while (this.isWord('and') || this.isSymbol('&&')) {
      const at = this.current;
      this.index++;
      const right = this.not();
      this.require(value.kind, 'boolean', at.text, at.position);
      this.require(right.kind, 'boolean', at.text, at.position);
      value = plain('boolean');
    }
    return value;
  }

  private not(): Typed {
    if (this.isWord('not') || this.isSymbol('!')) {
      const at = this.current;
      this.index++;
      const operand = this.not();
      this.require(operand.kind, 'boolean', 'not', at.position);
      return plain(operand.kind);
    }
    return this.comparison();
  }

  private comparison(): Typed {
    const left = this.additive();
    if (!this.isComparison()) return left;
    const at = this.current;
    this.index++;
    const right = this.additive();
    if (this.isComparison()) fail('chain', this.current.position);
    if (at.text === '==' || at.text === '!=') {
      if (left.kind !== right.kind) fail('sameKind', at.position);
    } else {
      this.require(left.kind, 'number', at.text, at.position);
      this.require(right.kind, 'number', at.text, at.position);
    }
    if (left.kind === 'number') this.together(left.unit, right.unit, at.position);
    return plain('boolean');
  }

  private additive(): Typed {
    let value = this.multiplicative();
    while (this.isSymbol('+') || this.isSymbol('-')) {
      const at = this.current;
      this.index++;
      const right = this.multiplicative();
      this.require(value.kind, 'number', at.text, at.position);
      this.require(right.kind, 'number', at.text, at.position);
      value = { kind: 'number', unit: this.together(value.unit, right.unit, at.position) };
    }
    return value;
  }

  private multiplicative(): Typed {
    let value = this.unary();
    while (this.isSymbol('*') || this.isSymbol('/')) {
      const at = this.current;
      this.index++;
      const right = this.unary();
      this.require(value.kind, 'number', at.text, at.position);
      this.require(right.kind, 'number', at.text, at.position);
      // Multiplying or dividing can change the unit (/ 3600 turns seconds into hours), so the result's isn't tracked.
      value = plain('number');
    }
    return value;
  }

  private unary(): Typed {
    if (this.isSymbol('-')) {
      const at = this.current;
      this.index++;
      const operand = this.unary();
      this.require(operand.kind, 'number', '-', at.position);
      return operand;
    }
    return this.primary();
  }

  private primary(): Typed {
    const token = this.current;
    switch (token.type) {
      case 'number':
        this.index++;
        if (!/^(\d+\.?\d*|\.\d+)$/.test(token.text)) fail('number', token.position, token.text);
        return plain('number');
      case 'text':
        this.index++;
        return plain('text');
      case 'name': {
        this.index++;
        const word = token.text.toLowerCase();
        if (word === 'true' || word === 'false') return plain('boolean');
        if (this.isSymbol('(')) return this.call(token);
        const kind = this.known.get(token.text);
        if (kind === undefined)
          fail(this.tables.has(token.text) ? 'tableValue' : 'unknownName', token.position, token.text);
        return { kind, unit: kind === 'number' ? (this.units.get(token.text) ?? null) : null };
      }
      case 'symbol':
        if (token.text === '(') {
          this.index++;
          const inner = this.or();
          if (!this.isSymbol(')')) fail('bracket', this.current.position);
          this.index++;
          return inner;
        }
        return fail('unexpected', token.position, token.text);
      default:
        return fail('ends', token.position);
    }
  }

  /** previous(Name) and hasPrevious(Name) take one declared run-state name, not an expression. Run state has no unit. */
  private stateCall(name: Token, fn: string): Typed {
    const argument = this.current;
    if (argument.type !== 'name') return fail('arguments', name.position, fn + '|1');
    this.index++;
    if (!this.isSymbol(')')) fail('call', this.current.position);
    this.index++;
    const kind = this.state.get(argument.text);
    if (kind === undefined) fail('unknownState', argument.position, argument.text);
    return plain(fn === 'hasprevious' ? 'boolean' : kind);
  }

  /** hasValue(Name) takes one input or setting name, not an expression. */
  private valueCall(name: Token): Typed {
    const argument = this.current;
    if (argument.type !== 'name') return fail('arguments', name.position, 'hasvalue|1');
    this.index++;
    if (!this.isSymbol(')')) fail('call', this.current.position);
    this.index++;
    if (!this.known.has(argument.text)) fail('unknownName', argument.position, argument.text);
    return plain('boolean');
  }

  /**
   * The name that is a whole argument, however bracketed, as the server reads a table or a column: brackets add no node
   * there. Null, with nothing read, when the argument is anything else.
   */
  private soleName(): Token | null {
    let at = this.index;
    let depth = 0;
    while (this.tokens[at].type === 'symbol' && this.tokens[at].text === '(') {
      at++;
      depth++;
    }
    const name = this.tokens[at];
    if (name.type !== 'name') return null;
    at++;
    for (; depth > 0; depth--, at++) if (this.tokens[at].type !== 'symbol' || this.tokens[at].text !== ')') return null;
    const after = this.tokens[at];
    if (after.type !== 'symbol' || (after.text !== ',' && after.text !== ')')) return null;
    this.index = at;
    return name;
  }

  /**
   * lookup(Table, Column, key) and inTable(Table, key): the table and the column are names, the key any expression of
   * the kind the table is keyed by. The key meets the key column's unit at the function name, as the server's RulesUnits.
   */
  private tableCall(name: Token, fn: string): Typed {
    const arity = () => fail('arguments', name.position, fn + '|' + (fn === 'lookup' ? '3' : '2'));
    if (this.isSymbol(')')) return arity();
    const tableAt = this.current.position;
    const table = this.soleName();
    const shape = table ? this.tables.get(table.text) : undefined;
    if (!table || !shape) return fail('unknownTable', table?.position ?? tableAt, fn);
    if (!this.isSymbol(',')) return arity();
    this.index++;
    let column: string | null = null;
    if (fn === 'lookup') {
      const columnAt = this.current.position;
      const named = this.soleName();
      if (!named || !shape.columns.includes(named.text))
        fail('unknownColumn', named?.position ?? columnAt, table.text + '|' + shape.columns.join(', '));
      column = named.text;
      if (!this.isSymbol(',')) return arity();
      this.index++;
    }
    const key = this.or();
    if (this.isSymbol(',')) return arity();
    if (!this.isSymbol(')')) fail('call', this.current.position);
    this.index++;
    if (key.kind !== (shape.textKeys ? 'text' : 'number'))
      fail('tableKey', name.position, table.text + '|' + (shape.textKeys ? 'text' : 'number'));
    if (key.kind === 'number') this.together(key.unit, shape.keyUnit, name.position);
    return column === null ? plain('boolean') : { kind: 'number', unit: shape.units.get(column) ?? null };
  }

  private call(name: Token): Typed {
    this.index++;
    const fn = name.text.toLowerCase();
    if (fn === 'previous' || fn === 'hasprevious') return this.stateCall(name, fn);
    if (fn === 'hasvalue') return this.valueCall(name);
    if (fn === 'lookup' || fn === 'intable') return this.tableCall(name, fn);
    const values: Typed[] = [];
    if (!this.isSymbol(')')) {
      values.push(this.or());
      while (this.isSymbol(',')) {
        this.index++;
        values.push(this.or());
      }
    }
    if (!this.isSymbol(')')) fail('call', this.current.position);
    this.index++;
    const arity = Object.hasOwn(functionArity, fn) ? functionArity[fn] : undefined;
    if (!arity) return fail('unknownFunction', name.position, fn);
    if (values.length < arity[0] || values.length > arity[1])
      fail(
        'arguments',
        name.position,
        fn + '|' + (arity[0] === arity[1] ? String(arity[0]) : arity[0] + ' to ' + arity[1]),
      );
    if (fn === 'if') {
      this.require(values[0].kind, 'boolean', 'if', name.position);
      if (values[1].kind !== values[2].kind) fail('ifKind', name.position);
      return {
        kind: values[1].kind,
        unit: values[1].kind === 'number' ? this.together(values[1].unit, values[2].unit, name.position) : null,
      };
    }
    for (const value of values) this.require(value.kind, 'number', fn, name.position);
    // round, ceil and floor take a number of digits after the value; abs takes one value. The rest put together
    // numbers of one unit, so the first two that differ are a warning.
    if (fn === 'abs' || fn === 'round' || fn === 'ceil' || fn === 'floor') return values[0];
    const before = this.warnings.length;
    let unit: string | null = null;
    for (const value of values) {
      unit = this.together(unit, value.unit, name.position);
      if (this.warnings.length > before) break;
    }
    return { kind: 'number', unit };
  }
}

/**
 * The kind and unit an expression produces, with where it puts together numbers in different units, or what is wrong
 * and where. Empty text is not an error here. The units follow the server's RulesUnits, case for case.
 */
export function checkExpression(
  text: string,
  names: readonly string[],
  state: ReadonlyMap<string, ExpressionKind> = new Map(),
  /** The kind of each name that is not a number, such as a yes or no setting or a list input; the rest are numbers. */
  kinds: ReadonlyMap<string, ExpressionKind> = new Map(),
  /** The unit of each number that has one: inputs, settings and calculations. */
  units: ReadonlyMap<string, string> = new Map(),
  /** The module's lookup tables by name, which lookup and inTable read. */
  tables: ReadonlyMap<string, ExpressionTable> = new Map(),
): ExpressionCheck | null {
  if (text.trim() === '') return null;
  const known = new Map<string, ExpressionKind>();
  for (const name of names) known.set(name, kinds.get(name) ?? 'number');
  try {
    const checker = new Checker(tokenize(text), known, new Map(state), units, tables);
    const value = checker.finish();
    return { kind: value.kind, unit: value.unit, warnings: checker.warnings };
  } catch (error) {
    if (error instanceof Failure) return { issue: error.issue };
    throw error;
  }
}
