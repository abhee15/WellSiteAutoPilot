import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringFlow';
import { loadAdapterOperations } from '../../src/views/adapterOperations';
import { getGuidedModuleAuthoringGuidance } from '../../src/api/generated/v1/sdk.gen';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
vi.mock('../../src/api/generated/v1/sdk.gen', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../src/api/generated/v1/sdk.gen')>()),
  getGuidedModuleAuthoringGuidance: vi.fn(),
}));
afterEach(cleanup);

describe('reading list in the inputs editor', () => {
  it('explains where the readings come from and that added ones leave the list', async () => {
    vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({ data: { readings: [] } } as never);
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
          },
        ],
      },
    ] as never);
    render(
      <InputsEditor
        providerKey="foresite"
        externalSources={[]}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={vi.fn()}
        onHint={vi.fn()}
      />,
    );
    const source = await screen.findByLabelText('Source');
    await screen.findByRole('option', { name: 'Current values' });
    fireEvent.change(source, { target: { value: 'current' } });
    expect(await screen.findByText(/A reading you have already added is not listed again/)).toBeTruthy();
    expect(screen.getByLabelText(/^Reading/).getAttribute('aria-describedby')).toBeTruthy();
  });
});

describe('pre-authoring well-type guidance (P222/P226)', () => {
  it('flags a reading ForeSite does not publish for the chosen well type, without removing it from the list', async () => {
    vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({
      data: {
        readings: [
          { quantity: 'PumpFillage', wellTypes: ['RRL'] },
          { quantity: 'MotorAmps', wellTypes: ['ESP'] },
        ],
      },
    } as never);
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
          },
        ],
      },
    ] as never);
    render(
      <InputsEditor
        providerKey="foresite"
        externalSources={[]}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={vi.fn()}
        onHint={vi.fn()}
      />,
    );
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    fireEvent.change(await screen.findByLabelText(/Expected well type/), { target: { value: 'ESP' } });
    expect(await screen.findByText(/PumpFillage.*not typical for ESP/)).toBeTruthy();
    // Still fully selectable: the flag is advisory, not a block.
    expect(screen.getByRole('option', { name: /PumpFillage.*not typical for ESP/ })).toBeTruthy();
  });

  it('does not flag a reading when no well type is expected, or a reading ForeSite does not catalogue at all', async () => {
    vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({
      data: { readings: [{ quantity: 'OtherQuantity', wellTypes: ['RRL'] }] },
    } as never);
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
          },
        ],
      },
    ] as never);
    render(
      <InputsEditor
        providerKey="foresite"
        externalSources={[]}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={vi.fn()}
        onHint={vi.fn()}
      />,
    );
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'current' } });
    // No well type chosen yet: never flagged.
    expect(screen.getByRole('option', { name: 'PumpFillage' })).toBeTruthy();
    // PumpFillage is not in ForeSite's catalogue here (only OtherQuantity is), so it is never second-guessed.
    fireEvent.change(await screen.findByLabelText(/Expected well type/), { target: { value: 'RRL' } });
    expect(screen.getByRole('option', { name: 'PumpFillage' })).toBeTruthy();
  });
});
