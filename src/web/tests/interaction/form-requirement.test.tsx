import { afterEach, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { englishMessages } from '../../src/localization';
import { SelectField, TextField } from '../../src/components/FormFields';

afterEach(cleanup);

it('marks a required field with an asterisk that assistive technology does not read twice', () => {
  const { container } = render(<TextField label="Name" required defaultValue="" />);
  const input = screen.getByRole('textbox', { name: 'Name' }) as HTMLInputElement;
  expect(input.required).toBe(true);
  expect(container.querySelector('.ui-field-mark-required')?.getAttribute('aria-hidden')).toBe('true');
  // The stylesheet draws the asterisk, so the label's text is its name alone.
  expect(container.querySelector('label')?.textContent).toBe('Name');
});

it('says Optional in words, as part of the control name, and never marks a plain field', () => {
  render(
    <>
      <TextField label="Reason" optional />
      <SelectField label="Unit">
        <option>psi</option>
      </SelectField>
    </>,
  );
  expect(screen.getByRole('textbox', { name: 'Reason Optional' })).toBeTruthy();
  expect(screen.getByRole('combobox', { name: 'Unit' })).toBeTruthy();
});

it('keeps requirement out of label strings, so every form marks it the same way', () => {
  const offenders = Object.entries(englishMessages).filter(([, text]) => /\((optional|required)\)/i.test(text));
  expect(offenders).toEqual([]);
});
