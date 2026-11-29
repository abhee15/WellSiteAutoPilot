import { describe, expect, it } from 'vitest';
import { locate, expressionAt, parseJson } from '../../src/views/rulesEditorSyntax';
import { symbolsFor } from '../../src/views/rulesEditorSymbols';
import { editorText, readEditorText } from '../../src/views/rulesEditorText';
import type { RulesCatalogue } from '../../src/views/rulesDiagnosticsApi';
import {
  addCalculation,
  addRule,
  emptyRules,
  parseRules,
  updateCalculation,
  updateRule,
} from '../../src/views/rulesModel';

const model = updateRule(
  addRule(updateCalculation(addCalculation(emptyRules, 'ratio'), 0, { expression: 'a / "b" + pressure' }), 'r1'),
  0,
  { when: 'ratio > 2 and oops' },
);
const text = editorText(model);

const catalogue: RulesCatalogue = {
  inputs: [{ name: 'pressure', unit: 'kPa' }],
  parameters: [{ name: 'limit', unit: null, default: 5, minimum: null, maximum: null }],
  calculations: [
    { name: 'ratio', unit: null, expression: 'a' },
    { name: 'later', unit: null, expression: 'b' },
  ],
  functions: [
    {
      name: 'min',
      signature: 'min(a, b, ...)',
      summary: 'Smallest value.',
      minimumArguments: 2,
      maximumArguments: null,
    },
  ],
  operators: [
    { symbol: 'and', summary: 'Both are true.' },
    { symbol: '+', summary: 'Add.' },
  ],
};

describe('reading editor text back into the rules', () => {
  it('round-trips the formatted model without change', () => {
    const read = readEditorText(text);
    expect(read.problem).toBeNull();
    expect(read.model).toEqual(model);
  });

  it('accepts members left out, as the model fills them in', () => {
    const read = readEditorText('{"rules":[{"id":"r","when":"a","reason":"x","outcomeCode":"o"}]}');
    expect(read.model?.rules[0]?.recommend).toBeNull();
  });

  it('refuses invalid JSON and says why', () => {
    expect(readEditorText('{"rules": [').problem).toMatch(/not valid JSON/);
  });

  it('refuses members and values the model would drop, naming the place', () => {
    expect(readEditorText('{"rules":[{"id":"r","extra":1}]}').problem).toContain('rules[0].extra');
    expect(readEditorText('{"rules":[{"id":5}]}').problem).toContain('rules[0].id');
    expect(readEditorText('[]').problem).toBeTruthy();
    expect(parseRules('{"rules":[]}')).not.toBeNull();
  });
});

describe('locating diagnostics in the text', () => {
  const tree = parseJson(text);
  const slice = (range: { from: number; to: number }) => text.slice(range.from, range.to);

  it('maps an offset inside an expression past JSON escapes', () => {
    const start = 'a / "b" + '.length;
    expect(slice(locate(tree, text, 'calculations[0].expression', start, start + 8))).toBe('pressure');
  });

  it('points at the right rule expression', () => {
    expect(slice(locate(tree, text, 'rules[0].when', 14, 18))).toBe('oops');
  });

  it('falls back to the start of the nearest place that exists', () => {
    const range = locate(tree, text, 'rules[9].when', null, null);
    expect([text[range.from], range.to - range.from]).toEqual(['[', 1]);
    expect(locate(tree, text, '', null, null)).toEqual({ from: 0, to: 1 });
  });
});

describe('expressions and their names', () => {
  const tree = parseJson(text);
  it('finds the expression around the cursor', () => {
    const at = text.indexOf('ratio > 2') + 5;
    expect(expressionAt(tree, text, at)).toMatchObject({ list: 'rules', index: 0, before: 'ratio' });
    expect(expressionAt(tree, text, text.indexOf('"ratio"') + 2)).toBeNull();
  });

  it('lets a calculation see only the calculations before it', () => {
    const names = (index: number, list: 'calculations' | 'rules') =>
      symbolsFor(catalogue, { list, index, from: 0, before: '', source: '' }).map((item) => item.name);
    expect(names(0, 'calculations')).toEqual(['pressure', 'limit', 'min', 'and']);
    expect(names(1, 'calculations')).toContain('ratio');
    expect(names(1, 'calculations')).not.toContain('later');
    expect(names(0, 'rules')).toContain('later');
  });
});
