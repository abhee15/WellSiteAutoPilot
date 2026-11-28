import { render, waitFor } from '@testing-library/react';
import { EditorView } from '@codemirror/view';
import { describe, expect, it, vi } from 'vitest';
import RulesCodeEditor from '../../src/views/RulesCodeEditor';
import { editorText } from '../../src/views/rulesEditorText';
import { addRule, emptyRules, updateRule } from '../../src/views/rulesModel';

const rules = updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' });

function open(props: Partial<Parameters<typeof RulesCodeEditor>[0]> = {}) {
  const onChange = vi.fn();
  const onProblem = vi.fn();
  const view = render(
    <RulesCodeEditor
      draftId={undefined}
      rules={rules}
      inputs={[]}
      readOnly={false}
      onChange={onChange}
      onProblem={onProblem}
      {...props}
    />,
  );
  const editor = EditorView.findFromDOM(view.container.querySelector<HTMLElement>('.cm-editor')!)!;
  const replace = (text: string) =>
    editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: text } });
  return { onChange, onProblem, editor, replace, view };
}

describe('rules code editor', () => {
  it('shows the saved rules as formatted text', () => {
    expect(open().editor.state.doc.toString()).toBe(editorText(rules));
  });

  it('applies an edited expression to the model', () => {
    const { onChange, replace } = open();
    replace(editorText(rules).replace('a > 1', 'a > 2'));
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange.mock.calls[0]![0].rules[0].when).toBe('a > 2');
  });

  it('keeps unreadable text out of the model and reports it, then clears it once fixed', async () => {
    const { onChange, onProblem, replace, view } = open();
    replace('{"rules": [');
    expect(onChange).not.toHaveBeenCalled();
    expect(onProblem).toHaveBeenLastCalledWith(expect.stringContaining('not valid JSON'));
    await waitFor(() => expect(view.getByRole('alert').textContent).toContain('not valid JSON'));
    replace(editorText(rules));
    expect(onProblem).toHaveBeenLastCalledWith(null);
  });

  it('refuses members the rules format would lose', () => {
    const { onChange, onProblem, replace } = open();
    replace('{"rules":[],"notes":"x"}');
    expect(onChange).not.toHaveBeenCalled();
    expect(onProblem).toHaveBeenLastCalledWith(expect.stringContaining('notes'));
  });

  it('cannot be edited once approved', () => {
    const { editor } = open({ readOnly: true });
    expect(editor.state.readOnly).toBe(true);
  });
});
