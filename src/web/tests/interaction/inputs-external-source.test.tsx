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

const externalSources = [
  { key: 'wami', displayName: 'WAMI' },
  { key: 'other', displayName: 'Other registered source' },
];

function mockProvider() {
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
}

describe('external source as a Source choice (gap-external-source-as-source)', () => {
  it('offers "External source" in the Source list only when the provider names any, and hides it otherwise', async () => {
    mockProvider();
    const { rerender } = render(
      <InputsEditor
        providerKey="foresite"
        externalSources={[]}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={vi.fn()}
        onHint={vi.fn()}
      />,
    );
    await screen.findByRole('option', { name: 'Current values' });
    expect(screen.queryByRole('option', { name: 'External source' })).toBeNull();

    rerender(
      <InputsEditor
        providerKey="foresite"
        externalSources={externalSources}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={vi.fn()}
        onHint={vi.fn()}
      />,
    );
    expect(await screen.findByRole('option', { name: 'External source' })).toBeTruthy();
  });

  it('adds a new input bound to the chosen external source in one action, tagging it with the predicted input id', async () => {
    mockProvider();
    const onEdit = vi.fn();
    const onHint = vi.fn();
    render(
      <InputsEditor
        providerKey="foresite"
        externalSources={externalSources}
        manifest={JSON.stringify({ moduleId: 'authoring.d1', version: '1.0.0', displayName: 'D1' })}
        hints={[]}
        onEdit={onEdit}
        onHint={onHint}
      />,
    );
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'external' } });
    fireEvent.change(await screen.findByLabelText('External source'), { target: { value: 'wami' } });
    fireEvent.change(await screen.findByLabelText(/Point name/), { target: { value: 'RemoteFillage' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add' }));

    expect(onEdit).toHaveBeenCalledTimes(1);
    const manifest = JSON.parse(onEdit.mock.calls[0][0] as string) as { dataRequirements: Record<string, unknown>[] };
    expect(manifest.dataRequirements[0]).toMatchObject({ id: 'input-1', quantity: 'RemoteFillage' });
    expect(onHint).toHaveBeenCalledWith('input-1', { inputId: 'input-1', externalSource: 'wami' });
  });

  it('lets an already-added input be read from an external source, or set back to the module\'s own provider, via the same Select control', async () => {
    mockProvider();
    const onHint = vi.fn();
    const manifest = JSON.stringify({
      moduleId: 'authoring.d1',
      version: '1.0.0',
      displayName: 'D1',
      dataRequirements: [{ id: 'input-1', quantity: 'PumpFillage', requiredCapability: 'engineering.current' }],
    });
    const { rerender } = render(
      <InputsEditor
        providerKey="foresite"
        externalSources={externalSources}
        manifest={manifest}
        hints={[]}
        onEdit={vi.fn()}
        onHint={onHint}
      />,
    );
    const readFrom = await screen.findByLabelText('Read from');
    expect((readFrom as HTMLSelectElement).value).toBe('');
    fireEvent.change(readFrom, { target: { value: 'wami' } });
    expect(onHint).toHaveBeenCalledWith('input-1', { inputId: 'input-1', externalSource: 'wami' });

    rerender(
      <InputsEditor
        providerKey="foresite"
        externalSources={externalSources}
        manifest={manifest}
        hints={[{ inputId: 'input-1', externalSource: 'wami' }]}
        onEdit={vi.fn()}
        onHint={onHint}
      />,
    );
    const reselected = await screen.findByLabelText('Read from');
    expect((reselected as HTMLSelectElement).value).toBe('wami');
    fireEvent.change(reselected, { target: { value: '' } });
    expect(onHint).toHaveBeenCalledWith('input-1', null);
  });
});
