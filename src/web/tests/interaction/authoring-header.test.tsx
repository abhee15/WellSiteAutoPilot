import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { ActionButton } from '../../src/components/ActionButton';
import { HelpText } from '../../src/components/HelpText';
import { TextField } from '../../src/components/FormFields';
import { AuthoringHeader } from '../../src/views/AuthoringHeader';

afterEach(cleanup);

test('an approved module reads as one line: the way back, its name as a heading, what it is and where it stands', () => {
  render(
    <AuthoringHeader
      title={<h2 className="authoring-header-name">Target fillage copy</h2>}
      provider="ForeSite"
      version="1.0.0"
      stage="approved"
      note={<p>Started from the sample Target fillage</p>}
      actions={
        <>
          <ActionButton label="Copy as new module" />
          <ActionButton label="Create new version" variant="primary" />
        </>
      }
    />,
  );
  const header = screen.getByRole('banner');
  // Icon-only, but still named, and a tooltip says where it goes.
  const back = within(header).getByRole('link', { name: 'All modules' });
  expect(back.getAttribute('href')).toBe('#authoring');
  expect(back.getAttribute('title')).toBe('All modules');
  expect(back.hasAttribute('data-icon-only')).toBe(true);
  expect(within(header).getByRole('heading', { level: 2, name: 'Target fillage copy' })).toBeTruthy();
  expect(within(header).getByText('ForeSite')).toBeTruthy();
  expect(within(header).getByText('v1.0.0')).toBeTruthy();
  // The status is a live region, so a change of state is heard.
  expect(within(header).getByRole('status').textContent).toBe('Approved');
  expect(
    within(header).getByText('Started from the sample Target fillage').closest('.authoring-header-note'),
  ).toBeTruthy();
  // Secondary first, the one primary action last.
  const buttons = within(header)
    .getAllByRole('button')
    .map((button) => button.textContent);
  expect(buttons).toEqual(['Copy as new module', 'Create new version']);
});

test('an editable name keeps its label for screen readers only, and its message and the actions’ reasons always show', () => {
  render(
    <AuthoringHeader
      title={<TextField label="Module name" hideLabel value="Plunger lift" readOnly aria-describedby="name-message" />}
      titleNote={<HelpText id="name-message">You already have a module called Plunger lift.</HelpText>}
      provider="CygNet"
      stage="draft"
      actionNote={<HelpText id="save-blocker">Name the module before saving.</HelpText>}
      actions={<ActionButton label="Save" variant="primary" disabled aria-describedby="save-blocker" />}
    />,
  );
  const name = screen.getByLabelText('Module name');
  expect(screen.getByText('Module name').closest('label')?.className).toContain('visually-hidden');
  expect(name.getAttribute('aria-describedby')).toBe('name-message');
  // The name's message is not the note about the module, which a narrow header leaves out.
  expect(screen.getByText(/already have a module called/).closest('.authoring-header-note')).toBeNull();
  expect(screen.getByText(/already have a module called/).closest('.authoring-header-about')).toBeTruthy();
  expect(screen.getByText('Name the module before saving.').closest('.authoring-header-action-note')).toBeTruthy();
  expect(screen.getByRole('status').textContent).toBe('Draft');
  expect(screen.queryByText(/^v/)).toBeNull();
});

test('a header with nothing to say under the row draws no empty line', () => {
  const { container } = render(
    <AuthoringHeader
      title={<h2>Submitted</h2>}
      provider="ForeSite"
      kind=".NET code"
      stage="inReview"
      actions={<ActionButton label="Withdraw from review" />}
    />,
  );
  expect(container.querySelector('.authoring-header-notes')).toBeNull();
  expect(screen.getByText('.NET code')).toBeTruthy();
  expect(screen.getByRole('status').textContent).toBe('In review');
});
