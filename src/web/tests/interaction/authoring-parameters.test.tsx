import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { ParametersEditor } from '../../src/views/AuthoringParameters';
import { addParameter, emptyRules } from '../../src/views/rulesModel';
import type { RulesModel } from '../../src/views/rulesModel';

afterEach(cleanup);

const withSetting = (id: string): RulesModel => addParameter(emptyRules, id);

it('adds a named setting, and removes one', () => {
  const onChange = vi.fn();
  const { rerender } = render(<ParametersEditor rules={emptyRules} takenNames={[]} onChange={onChange} />);
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'targetSpm' } });
  fireEvent.click(screen.getByRole('button', { name: 'Add setting' }));
  expect(onChange).toHaveBeenCalledTimes(1);
  expect(onChange.mock.calls[0][0].parameters[0].id).toBe('targetSpm');

  rerender(<ParametersEditor rules={withSetting('targetSpm')} takenNames={[]} onChange={onChange} />);
  fireEvent.click(screen.getByRole('button', { name: 'Remove setting' }));
  expect(onChange.mock.calls[1][0].parameters).toHaveLength(0);
});

it('flags a setting name that is not valid or is already an input, and edits kind and values', () => {
  const onChange = vi.fn();
  const rules = withSetting('1 bad name');
  const { rerender } = render(<ParametersEditor rules={rules} takenNames={[]} onChange={onChange} />);
  expect(screen.getAllByText(/Use letters, digits and underscores/).length).toBeGreaterThan(0);

  rerender(<ParametersEditor rules={withSetting('PumpFillage')} takenNames={['PumpFillage']} onChange={onChange} />);
  expect(document.querySelector('.ui-field-message[data-error]')).not.toBeNull();

  const kind = screen.getByLabelText('Kind');
  fireEvent.change(kind, { target: { value: 'enum' } });
  expect(onChange.mock.calls.at(-1)?.[0].parameters[0].kind).toBe('enum');
  fireEvent.change(kind, { target: { value: 'bool' } });
  expect(onChange.mock.calls.at(-1)?.[0].parameters[0].kind).toBe('bool');
});
