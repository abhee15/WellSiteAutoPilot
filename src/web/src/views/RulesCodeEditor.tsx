import { autocompletion, completionKeymap } from '@codemirror/autocomplete';
import { defaultKeymap, history, historyKeymap } from '@codemirror/commands';
import { json, jsonParseLinter } from '@codemirror/lang-json';
import { bracketMatching } from '@codemirror/language';
import { linter, lintGutter } from '@codemirror/lint';
import type { Diagnostic } from '@codemirror/lint';
import { EditorState, StateEffect, StateField } from '@codemirror/state';
import { EditorView, keymap, lineNumbers } from '@codemirror/view';
import { useEffect, useMemo, useRef, useState } from 'react';
import { DataTable } from '../components/DataTable';
import { Notice } from '../components/Notice';
import { Section } from '../components/Section';
import { t } from '../localization';
import type { RulesCatalogue, RulesRequestInput } from './rulesDiagnosticsApi';
import { locate, parseJson } from './rulesEditorSyntax';
import { completionSource, hoverSource } from './rulesEditorSymbols';
import { editorText, readEditorText } from './rulesEditorText';
import type { RulesModel } from './rulesModel';
import { useRuleDiagnostics } from './useRuleDiagnostics';

const setServerDiagnostics = StateEffect.define<Diagnostic[]>();

/** The server's findings, kept as ranges that follow the text while it is edited, until the next answer replaces them. */
const serverDiagnostics = StateField.define<Diagnostic[]>({
  create: () => [],
  update(found, transaction) {
    for (const effect of transaction.effects) if (effect.is(setServerDiagnostics)) return effect.value;
    if (!transaction.docChanged) return found;
    return found.map((item) => {
      const from = transaction.changes.mapPos(item.from, 1);
      return { ...item, from, to: Math.max(from, transaction.changes.mapPos(item.to, -1)) };
    });
  },
});

const theme = EditorView.theme({
  '&': {
    border: 'var(--border-width-thin) solid var(--color-border-control)',
    borderRadius: 'var(--radius-8)',
    backgroundColor: 'var(--color-surface-input)',
    color: 'var(--color-text-control)',
    fontSize: 'var(--font-size-control)',
  },
  '&.cm-focused': { outline: 'var(--border-width-thick) solid var(--color-focus-ring)' },
  // The editor's own cursor and bracket colours assume a light background.
  '&.cm-editor .cm-content': { caretColor: 'var(--color-text-control)' },
  '&.cm-editor .cm-cursor': { borderLeftColor: 'var(--color-text-control)' },
  '&.cm-editor .cm-matchingBracket': {
    backgroundColor: 'var(--color-surface-group-hover)',
    outline: 'var(--border-width-thin) solid var(--color-border-control)',
  },
  '.cm-scroller': { minHeight: 'var(--layout-pane-height-min)', maxHeight: '70vh' },
  '.cm-gutters': {
    backgroundColor: 'var(--color-surface-canvas)',
    color: 'var(--color-text-muted)',
    border: 'none',
  },
  '.cm-tooltip': {
    border: 'var(--border-width-thin) solid var(--color-border-subtle)',
    backgroundColor: 'var(--color-surface-panel)',
    color: 'var(--color-text-primary)',
  },
  '.rules-editor-tooltip': { display: 'grid', gap: 'var(--space-4)', padding: 'var(--space-8)' },
});

/**
 * The rules as text. Valid text becomes the rules model on every change, so the Workflow view and the saved draft
 * always hold what is written here; text the model cannot hold is reported and kept out of the model.
 */
export default function RulesCodeEditor({
  draftId,
  rules,
  inputs,
  readOnly,
  onChange,
  onProblem,
}: {
  draftId: string | undefined;
  rules: RulesModel;
  inputs: RulesRequestInput[];
  readOnly: boolean;
  onChange: (next: RulesModel) => void;
  onProblem: (problem: string | null) => void;
}) {
  const host = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView | null>(null);
  const catalogue = useRef<RulesCatalogue | null>(null);
  const latest = useRef({ onChange, onProblem });
  latest.current = { onChange, onProblem };
  const [model, setModel] = useState(rules);
  const [problem, setProblem] = useState<string | null>(null);
  const modelJson = useMemo(() => JSON.stringify(model), [model]);
  const { result, failed } = useRuleDiagnostics(draftId, modelJson, inputs);
  const [initial] = useState(() => ({ text: editorText(rules), json: JSON.stringify(rules) }));
  const appliedJson = useRef(initial.json);
  catalogue.current = result?.catalogue ?? catalogue.current;

  useEffect(() => {
    const editor = new EditorView({
      parent: host.current!,
      state: EditorState.create({
        doc: initial.text,
        extensions: [
          lineNumbers(),
          history(),
          bracketMatching(),
          json(),
          keymap.of([...completionKeymap, ...defaultKeymap, ...historyKeymap]),
          autocompletion({ override: [completionSource(() => catalogue.current)] }),
          hoverSource(() => catalogue.current),
          serverDiagnostics,
          lintGutter(),
          linter((source) => [...jsonParseLinter()(source), ...source.state.field(serverDiagnostics)], {
            delay: 200,
            needsRefresh: (update) =>
              update.transactions.some((tr) => tr.effects.some((e) => e.is(setServerDiagnostics))),
          }),
          EditorState.readOnly.of(readOnly),
          EditorView.editable.of(!readOnly),
          EditorView.contentAttributes.of({ 'aria-label': t('flow.editorLabel') }),
          EditorView.updateListener.of((update) => {
            if (!update.docChanged) return;
            const read = readEditorText(update.state.doc.toString());
            setProblem(read.problem);
            latest.current.onProblem(read.problem);
            if (!read.model) return;
            const next = JSON.stringify(read.model);
            if (next === appliedJson.current) return;
            appliedJson.current = next;
            setModel(read.model);
            latest.current.onChange(read.model);
          }),
          theme,
        ],
      }),
    });
    view.current = editor;
    return () => {
      latest.current.onProblem(null);
      editor.destroy();
    };
  }, [initial, readOnly]);

  useEffect(() => {
    const editor = view.current;
    if (!editor || !result || result.forJson !== modelJson || problem !== null) return;
    const text = editor.state.doc.toString();
    const tree = parseJson(text);
    editor.dispatch({
      effects: setServerDiagnostics.of(
        result.diagnostics.map((item) => ({
          ...locate(tree, text, item.path, item.start, item.end),
          severity: item.severity === 'error' ? 'error' : 'warning',
          message: item.message,
        })),
      ),
    });
  }, [result, modelJson, problem]);

  const found = result && result.forJson === modelJson ? result.diagnostics : [];
  return (
    <Section title={t('flow.editorTitle')} hint={t('flow.editorHint')}>
      {problem && <Notice tone="error">{problem}</Notice>}
      {!draftId && (
        <Notice tone="info" announce={false}>
          {t('flow.editorSaveToCheck')}
        </Notice>
      )}
      {failed && <Notice tone="error">{t('flow.editorCheckFailed')}</Notice>}
      <div ref={host} />
      {found.length === 0 ? (
        draftId &&
        result &&
        !problem && (
          <Notice tone="success" announce={false}>
            {t('flow.editorNoProblems')}
          </Notice>
        )
      ) : (
        <DataTable label={t('flow.editorProblems')}>
          <thead>
            <tr>
              <th scope="col">{t('flow.editorLocation')}</th>
              <th scope="col">{t('flow.editorProblem')}</th>
            </tr>
          </thead>
          <tbody>
            {found.map((item, index) => (
              <tr key={index}>
                <th scope="row">{item.path || t('flow.editorWholeText')}</th>
                <td>{item.message}</td>
              </tr>
            ))}
          </tbody>
        </DataTable>
      )}
    </Section>
  );
}
