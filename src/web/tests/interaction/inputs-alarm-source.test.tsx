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

function mockProvider(servesAlarmCounts: boolean) {
  vi.mocked(getGuidedModuleAuthoringGuidance).mockResolvedValue({ data: { readings: [] } } as never);
  vi.mocked(loadAdapterOperations).mockResolvedValue([
    {
      adapterKey: 'foresite',
      displayName: 'ForeSite',
      description: 'ForeSite',
      capabilities: [],
      servesAlarmCounts,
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
}

const blankManifest = JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' });

describe('"Active alarms" as a Source choice (gap4-alarm-ui)', () => {
  it('offers "Active alarms" in the Source list only when the provider serves alarm counts, and hides it otherwise', async () => {
    mockProvider(false);
    const { unmount } = render(
      <InputsEditor providerKey="foresite" externalSources={[]} manifest={blankManifest} hints={[]} onEdit={vi.fn()} onHint={vi.fn()} />,
    );
    await screen.findByRole('option', { name: 'Current values' });
    expect(screen.queryByRole('option', { name: 'Active alarms' })).toBeNull();
    unmount();

    mockProvider(true);
    render(
      <InputsEditor providerKey="foresite" externalSources={[]} manifest={blankManifest} hints={[]} onEdit={vi.fn()} onHint={vi.fn()} />,
    );
    expect(await screen.findByRole('option', { name: 'Active alarms' })).toBeTruthy();
  });

  it('adds a bare active-alarm-count input with no type id, and a type-qualified one when a type id is given', async () => {
    mockProvider(true);
    const onEdit = vi.fn();
    render(
      <InputsEditor providerKey="foresite" externalSources={[]} manifest={blankManifest} hints={[]} onEdit={onEdit} onHint={vi.fn()} />,
    );
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'alarm' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    expect(onEdit).toHaveBeenCalledTimes(1);
    const first = JSON.parse(onEdit.mock.calls[0][0] as string) as { dataRequirements: Record<string, unknown>[] };
    expect(first.dataRequirements[0]).toMatchObject({ quantity: 'ActiveAlarmCount', canonicalUnit: 'count' });

    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'alarm' } });
    fireEvent.change(screen.getByLabelText('Alarm type id (optional)'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));
    const second = JSON.parse(onEdit.mock.calls[1][0] as string) as { dataRequirements: Record<string, unknown>[] };
    expect(second.dataRequirements[0]).toMatchObject({ quantity: 'ActiveAlarmCount:3', canonicalUnit: 'count' });
  });
});
