import type { CompletionContext, CompletionResult } from '@codemirror/autocomplete';
import { syntaxTree } from '@codemirror/language';
import { hoverTooltip } from '@codemirror/view';
import { t } from '../localization';
import { expressionAt } from './rulesEditorSyntax';
import type { ExpressionContext } from './rulesEditorSyntax';
import type { RulesCatalogue } from './rulesDiagnosticsApi';

export type EditorSymbol = {
  name: string;
  kind: 'variable' | 'function' | 'keyword';
  /** Short text shown beside the name in the list. */
  detail: string;
  /** What it is, shown on hover and next to the highlighted entry. */
  info: string;
};

const withUnit = (kind: string, unit: string | null) => (unit ? `${kind} · ${unit}` : kind);
const quoted = (values: string[]) => values.map((value) => `"${value}"`).join(', ');

/** The names an expression can use at this place. A calculation only sees the calculations written before it. */
export function symbolsFor(catalogue: RulesCatalogue, context: ExpressionContext): EditorSymbol[] {
  const earlier = context.list === 'calculations' ? context.index : catalogue.calculations.length;
  return [
    ...catalogue.inputs.map((item) => ({
      name: item.name,
      kind: 'variable' as const,
      detail: item.unit ?? '',
      info:
        withUnit(t('flow.editorInput'), item.unit) +
        (item.required === false ? ' · ' + t('flow.editorOptional') : '') +
        (item.values ? ' · ' + quoted(item.values) : ''),
    })),
    ...catalogue.parameters.map((item) => ({
      name: item.name,
      kind: 'variable' as const,
      detail: item.unit ?? '',
      info:
        withUnit(t('flow.editorSetting'), item.unit) +
        (item.values ? ' · ' + quoted(item.values) : '') +
        (item.kind === 'enum'
          ? item.defaultValue
            ? ' · ' + t('flow.editorDefault', { value: item.defaultValue })
            : ''
          : item.default === null
            ? item.optional
              ? ' · ' + t('flow.editorOptional')
              : ''
            : ' · ' + t('flow.editorDefault', { value: item.default })),
    })),
    ...catalogue.calculations.slice(0, earlier).map((item) => ({
      name: item.name,
      kind: 'variable' as const,
      detail: item.unit ?? '',
      info:
        (item.kind === 'bool' ? t('flow.editorCondition') : withUnit(t('flow.editorCalculation'), item.unit)) +
        ' · ' +
        item.expression,
    })),
    ...catalogue.functions.map((item) => ({
      name: item.name,
      kind: 'function' as const,
      detail: item.signature,
      info: item.summary,
    })),
    ...catalogue.operators
      .filter((item) => /^[a-z]+$/.test(item.symbol))
      .map((item) => ({ name: item.symbol, kind: 'keyword' as const, detail: '', info: item.summary })),
  ];
}

export function completionSource(catalogue: () => RulesCatalogue | null) {
  return (context: CompletionContext): CompletionResult | null => {
    const known = catalogue();
    const place = known ? expressionAt(syntaxTree(context.state), context.state.doc.toString(), context.pos) : null;
    if (!known || !place) return null;
    const word = /[A-Za-z_][A-Za-z0-9_]*$/.exec(place.before);
    if (!word && !context.explicit) return null;
    return {
      from: context.pos - (word?.[0].length ?? 0),
      options: symbolsFor(known, place).map((item) => ({
        label: item.name,
        type: item.kind,
        detail: item.detail,
        info: item.info,
      })),
      validFor: /^[A-Za-z0-9_]*$/,
    };
  };
}

export function hoverSource(catalogue: () => RulesCatalogue | null) {
  return hoverTooltip((view, position) => {
    const known = catalogue();
    const place = known ? expressionAt(syntaxTree(view.state), view.state.doc.toString(), position) : null;
    if (!known || !place) return null;
    const at = position - place.from;
    for (const word of place.source.matchAll(/[A-Za-z_][A-Za-z0-9_]*/g)) {
      if (at < word.index || at > word.index + word[0].length) continue;
      const symbol = symbolsFor(known, place).find((item) => item.name === word[0]);
      if (!symbol) return null;
      return {
        pos: place.from + word.index,
        end: place.from + word.index + word[0].length,
        create: () => {
          const dom = document.createElement('div');
          dom.className = 'rules-editor-tooltip';
          const name = document.createElement('strong');
          name.textContent = symbol.detail && symbol.kind === 'function' ? symbol.detail : symbol.name;
          const info = document.createElement('span');
          info.textContent = symbol.info;
          dom.append(name, info);
          return { dom };
        },
      };
    }
    return null;
  });
}
