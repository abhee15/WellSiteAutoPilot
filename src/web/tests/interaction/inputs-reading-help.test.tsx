import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringFlow';
import { loadAdapterOperations } from '../../src/views/adapterOperations';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);

describe('reading list in the inputs editor', () => {
  it('explains where the readings come from and that added ones leave the list', async () => {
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
