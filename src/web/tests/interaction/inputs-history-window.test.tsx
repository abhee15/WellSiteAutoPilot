import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringInputs';
import { RulesReview } from '../../src/views/AuthoringReview';
import { loadAdapterOperations } from '../../src/views/adapterOperations';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);

const blankManifest = JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' });

function mockProvider() {
  vi.mocked(loadAdapterOperations).mockResolvedValue([
    {
      adapterKey: 'foresite',
      displayName: 'ForeSite',
      description: 'ForeSite',
      capabilities: [],
      operations: [
        {
          key: 'pump',
          displayName: 'PumpFillage',
          capability: 'CurrentData',
          capabilityId: 'engineering.current',
          quantity: 'PumpFillage',
          unit: '%',
        },
      ],
    },
  ] as never);
}

async function openHistoryForm(onEdit = vi.fn()) {
  mockProvider();
  render(
    <InputsEditor
      providerKey="foresite"
      externalSources={[]}
      manifest={blankManifest}
      hints={[]}
      onEdit={onEdit}
      onHint={vi.fn()}
    />,
  );
  fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'history' } });
  fireEvent.change(await screen.findByLabelText('Reading'), { target: { value: 'PumpFillage' } });
  return onEdit;
}

const added = (onEdit: ReturnType<typeof vi.fn>, call = 0) =>
  (JSON.parse(onEdit.mock.calls[call][0] as string) as { dataRequirements: Record<string, unknown>[] })
    .dataRequirements[0];

describe('a history window in minutes or hours (gap 44)', () => {
  it('adds a window given in hours as minutes, named the way it was given', async () => {
    const onEdit = await openHistoryForm();
    fireEvent.change(screen.getByLabelText('Window unit'), { target: { value: 'h' } });
    const window = screen.getByLabelText('Window') as HTMLInputElement;
    // 60 minutes is the same window as 1 hour, so switching the unit keeps it.
    expect(window.value).toBe('1');
    expect(window.min).toBe('1');
    expect(window.max).toBe('168');
    fireEvent.change(window, { target: { value: '6' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(added(onEdit)).toMatchObject({ windowMinutes: 360, alias: 'PumpFillageAverage6h' });
  });

  it('keeps minutes as the default unit, and refuses a window outside what the server reads', async () => {
    const onEdit = await openHistoryForm();
    const window = screen.getByLabelText('Window') as HTMLInputElement;
    expect(window.min).toBe('5');
    expect(window.max).toBe('10080');
    fireEvent.change(window, { target: { value: '4' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(onEdit).not.toHaveBeenCalled();
    fireEvent.change(window, { target: { value: '90' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(added(onEdit)).toMatchObject({ windowMinutes: 90, alias: 'PumpFillageAverage90m' });
  });

  it('keeps the typed amount when switching units would not give a whole number', async () => {
    await openHistoryForm();
    const window = screen.getByLabelText('Window') as HTMLInputElement;
    fireEvent.change(window, { target: { value: '90' } });
    fireEvent.change(screen.getByLabelText('Window unit'), { target: { value: 'h' } });
    expect(window.value).toBe('90');
  });

  it('shows a saved window in hours when it is whole hours, and in minutes otherwise', () => {
    const manifest = JSON.stringify({
      moduleId: 'authoring.d1',
      version: '1.0.0',
      displayName: 'D1',
      dataRequirements: [
        {
          id: 'input-1',
          quantity: 'PumpFillage',
          canonicalUnit: '%',
          access: 'History',
          requiredCapability: 'engineering.history',
          windowMinutes: 360,
          aggregation: 'average',
          alias: 'FillSix',
        },
        {
          id: 'input-2',
          quantity: 'CurrentSPM',
          canonicalUnit: 'SPM',
          access: 'History',
          requiredCapability: 'engineering.history',
          windowMinutes: 90,
          aggregation: 'max',
          alias: 'SpmNinety',
        },
      ],
    });
    render(
      <RulesReview
        rulesJson={JSON.stringify({ parameters: [], calculations: [], rules: [] })}
        manifestJson={manifest}
      />,
    );
    expect(screen.getByText('Average, 6 h')).toBeTruthy();
    expect(screen.getByText('Highest value, 1 h 30 min')).toBeTruthy();
  });
});
