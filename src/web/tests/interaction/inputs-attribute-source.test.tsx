import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringInputs';
import { loadAdapterOperations } from '../../src/views/adapterOperations';
import { sourceOf } from '../../src/views/AuthoringInputCard';
import {
  addAttributeInput,
  attributeCapability,
  attributeOptionsFrom,
  attributeValuesFrom,
  blankContractManifest,
  sourceOptionsFrom,
} from '../../src/views/contractManifest';

vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);

const pump = {
  key: 'pump',
  displayName: 'PumpFillage',
  capability: 'CurrentData',
  capabilityId: 'engineering.current',
  quantity: 'PumpFillage',
};
const deviceType = {
  key: 'attribute.device-type',
  displayName: 'Controller device type',
  capability: 'ConfigurationData',
  capabilityId: 'asset.attribute',
  quantity: 'DeviceType',
  valueExamples: ['WellPilotRPOC', 'LufkinSam'],
};

function mockProvider(operations: object[]) {
  vi.mocked(loadAdapterOperations).mockResolvedValue([
    { adapterKey: 'foresite', displayName: 'ForeSite', description: 'ForeSite', capabilities: [], operations },
  ] as never);
}

function renderEditor(onEdit = vi.fn()) {
  render(
    <InputsEditor
      providerKey="foresite"
      externalSources={[]}
      manifest={blankContractManifest('Rotaflex')}
      hints={[]}
      onEdit={onEdit}
      onHint={vi.fn()}
    />,
  );
  return onEdit;
}

describe('asset attribute inputs (gap 52)', () => {
  it('lists the attributes an adapter declares, with their examples, and never offers one as a numeric reading', () => {
    const adapters = [
      { adapterKey: 'a', displayName: 'A', operations: [pump, deviceType] },
      { adapterKey: 'b', displayName: 'B', operations: [{ ...deviceType, valueExamples: ['LufkinSam', 'AEBEAM'] }] },
    ] as never;
    expect(attributeOptionsFrom(adapters)).toEqual([
      {
        quantity: 'DeviceType',
        displayName: 'Controller device type',
        valueExamples: ['WellPilotRPOC', 'LufkinSam', 'AEBEAM'],
      },
    ]);
    expect(sourceOptionsFrom(adapters).map((option) => option.quantity)).toEqual(['PumpFillage']);
  });

  it('reads typed values one per line or comma separated, and refuses an empty, oversized or too long list', () => {
    expect(attributeValuesFrom(' WellPilotRPOC, LufkinSam\nAEBEAM,,LufkinSam ')).toEqual([
      'WellPilotRPOC',
      'LufkinSam',
      'AEBEAM',
    ]);
    expect(attributeValuesFrom(' , \n')).toBeNull();
    expect(attributeValuesFrom('x'.repeat(65))).toBeNull();
    expect(attributeValuesFrom(Array.from({ length: 33 }, (_, index) => 'V' + index).join(','))).toBeNull();
  });

  it('adds an attribute as a text enum input with no unit or age, once', () => {
    const blank = blankContractManifest('Rotaflex');
    const added = addAttributeInput(blank, 'DeviceType', ['WellPilotRPOC', 'LufkinSam']);
    const input = (JSON.parse(added) as { dataRequirements: Record<string, unknown>[] }).dataRequirements[0];
    expect(input).toMatchObject({
      quantity: 'DeviceType',
      access: 'Current',
      canonicalUnit: null,
      maximumAgeSeconds: null,
      allowUncertainQuality: true,
      requiredCapability: attributeCapability,
      values: ['WellPilotRPOC', 'LufkinSam'],
      valueSchema: { schemaId: 'authoring.input-1.string/v1', schema: { type: 'string' } },
    });
    expect(sourceOf(input.requiredCapability)).toBe('attribute');
    expect(addAttributeInput(added, 'DeviceType', ['AEBEAM'])).toBe(added);
    expect(addAttributeInput(blank, 'DeviceType', [])).toBe(blank);
    expect(addAttributeInput(blank, 'DeviceType', ['A', 'A'])).toBe(blank);
  });

  it('offers "Asset attribute" only when the provider declares an attribute', async () => {
    mockProvider([pump]);
    renderEditor();
    await screen.findByRole('option', { name: 'Current values' });
    expect(screen.queryByRole('option', { name: 'Asset attribute' })).toBeNull();
    cleanup();

    mockProvider([pump, deviceType]);
    renderEditor();
    expect(await screen.findByRole('option', { name: 'Asset attribute' })).toBeTruthy();
  });

  it('adds the chosen attribute with the values typed, showing the known values as help', async () => {
    mockProvider([pump, deviceType]);
    const onEdit = renderEditor();
    fireEvent.change(await screen.findByLabelText('Source'), { target: { value: 'attribute' } });
    const add = screen.getByRole('button', { name: 'Add' });
    expect((add as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText('Attribute'), { target: { value: 'DeviceType' } });
    expect(screen.getByText(/Known values: WellPilotRPOC, LufkinSam/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText(/^Values this module handles/), {
      target: { value: 'WellPilotRPOC, AEBEAM' },
    });
    fireEvent.click(add);
    expect(onEdit).toHaveBeenCalledTimes(1);
    const manifest = JSON.parse(onEdit.mock.calls[0][0] as string) as { dataRequirements: Record<string, unknown>[] };
    expect(manifest.dataRequirements[0]).toMatchObject({
      quantity: 'DeviceType',
      requiredCapability: 'asset.attribute',
      values: ['WellPilotRPOC', 'AEBEAM'],
    });
  });
});
