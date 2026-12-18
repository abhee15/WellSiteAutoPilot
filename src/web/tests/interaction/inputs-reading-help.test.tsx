import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringInputs';
import { loadAdapterOperations } from '../../src/views/adapterOperations';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);

const read = (quantity: string, extra: Record<string, unknown> = {}) => ({
  key: 'read.' + quantity,
  displayName: quantity,
  capability: 'CurrentData',
  capabilityId: 'engineering.current',
  quantity,
  ...extra,
});

function renderEditor(providerKey: string) {
  render(
    <InputsEditor
      providerKey={providerKey}
      externalSources={[]}
      manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
      hints={[]}
      onEdit={vi.fn()}
      onHint={vi.fn()}
    />,
  );
}

const foresite = {
  adapterKey: 'foresite',
  displayName: 'ForeSite',
  description: 'ForeSite',
  capabilities: [],
  assetTypes: [
    {
      resourceKind: 'foresite.well',
      singular: 'well',
      plural: 'wells',
      classification: {
        attributeKey: 'wellType',
        label: 'Well type',
        classes: [
          { key: 'RRL', displayName: 'RRL' },
          { key: 'ESP', displayName: 'ESP' },
        ],
      },
    },
  ],
  operations: [
    read('PumpFillage', { resourceKind: 'foresite.well', appliesTo: ['RRL'] }),
    read('MotorAmps', { resourceKind: 'foresite.well', appliesTo: ['ESP'] }),
    read('Uptime', { resourceKind: 'foresite.well' }),
  ],
};

describe('reading list in the inputs editor', () => {
  it('explains where the readings come from and that added ones leave the list', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([
      { ...foresite, assetTypes: undefined, operations: [read('PumpFillage')] },
    ] as never);
    renderEditor('foresite');
    const source = await screen.findByLabelText('Source');
    await screen.findByRole('option', { name: 'Current values' });
    fireEvent.change(source, { target: { value: 'current' } });
    expect(await screen.findByText(/Added readings are not listed again/)).toBeTruthy();
    expect(screen.getByLabelText(/^Reading/).getAttribute('aria-describedby')).toBeTruthy();
    // An adapter that does not sort its assets into classes offers no class to expect.
    expect(screen.queryByLabelText(/Well type/)).toBeNull();
  });
});

describe('pre-authoring class guidance from the draft adapter (P222/P226)', () => {
  it('flags a reading the adapter does not describe for the chosen class, without removing it from the list', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([foresite] as never);
    renderEditor('foresite');
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    fireEvent.change(await screen.findByLabelText(/Well type/), { target: { value: 'ESP' } });
    // Still fully selectable: the flag is advisory, not a block.
    expect(await screen.findByRole('option', { name: /PumpFillage.*not typical for ESP/ })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'MotorAmps' })).toBeTruthy();
    // A reading described for every class is never flagged.
    expect(screen.getByRole('option', { name: 'Uptime' })).toBeTruthy();
  });

  it('does not flag a reading when no class is expected', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([foresite] as never);
    renderEditor('foresite');
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    expect(await screen.findByRole('option', { name: 'PumpFillage' })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'MotorAmps' })).toBeTruthy();
  });

  it('uses another adapter’s own classification, label and class names, and ignores adapters the draft is not pinned to', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([
      foresite,
      {
        adapterKey: 'acme',
        displayName: 'Acme',
        description: 'Acme',
        capabilities: [],
        assetTypes: [
          {
            resourceKind: 'acme.compressor',
            singular: 'compressor',
            plural: 'compressors',
            classification: {
              attributeKey: 'drive',
              label: 'Drive kind',
              classes: [
                { key: 'gas', displayName: 'Gas engine' },
                { key: 'electric', displayName: 'Electric motor' },
              ],
            },
          },
        ],
        operations: [
          read('FuelRate', { resourceKind: 'acme.compressor', appliesTo: ['gas'] }),
          read('DischargePressure', { resourceKind: 'acme.compressor' }),
        ],
      },
    ] as never);
    renderEditor('acme');
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    const drive = await screen.findByLabelText(/Drive kind/);
    expect(screen.queryByLabelText(/Well type/)).toBeNull();
    expect(screen.getByRole('option', { name: 'Electric motor' })).toBeTruthy();
    fireEvent.change(drive, { target: { value: 'electric' } });
    expect(await screen.findByRole('option', { name: /FuelRate.*not typical for Electric motor/ })).toBeTruthy();
    expect(screen.getByRole('option', { name: 'DischargePressure' })).toBeTruthy();
    expect(screen.queryByRole('option', { name: /PumpFillage/ })).toBeNull();
  });
});

describe('named readings follow the adapter’s own whole-name pattern', () => {
  const named = (pattern: string) => ({
    adapterKey: 'acme',
    displayName: 'Acme',
    description: 'Acme',
    capabilities: [],
    servesNamedPoints: true,
    operations: [read('TAG_1', { quantityPattern: pattern })],
  });

  it('accepts a name the pattern matches as a whole and refuses one it does not', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([named('TAG_[0-9]{1,4}')] as never);
    renderEditor('acme');
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    const name = await screen.findByLabelText(/Point name/);
    const add = () => screen.getByRole('button', { name: 'Add' });
    fireEvent.change(name, { target: { value: 'TAG_12' } });
    expect(add().hasAttribute('disabled')).toBe(false);
    fireEvent.change(name, { target: { value: 'TAG_12x' } });
    expect(add().hasAttribute('disabled')).toBe(true);
    fireEvent.change(name, { target: { value: 'XTAG_12' } });
    expect(add().hasAttribute('disabled')).toBe(true);
  });

  it('leaves a pattern this browser cannot read to the server', async () => {
    vi.mocked(loadAdapterOperations).mockResolvedValue([named('(?<x')] as never);
    renderEditor('acme');
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    const name = await screen.findByLabelText(/Point name/);
    const add = () => screen.getByRole('button', { name: 'Add' });
    expect(add().hasAttribute('disabled')).toBe(true);
    fireEvent.change(name, { target: { value: 'anything goes' } });
    expect(add().hasAttribute('disabled')).toBe(false);
  });
});
