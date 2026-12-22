import { useState } from 'react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { InputsEditor } from '../../src/views/AuthoringInputs';
import { loadAdapterOperations } from '../../src/views/adapterOperations';

// Gap 43: group and element names differ between controllers, so a setpoint input already on a draft (one a sample
// suggested, for example) can be pointed at another place on the controller without removing it.
vi.mock('../../src/views/adapterOperations', () => ({ loadAdapterOperations: vi.fn() }));
afterEach(cleanup);
beforeEach(() => {
  vi.mocked(loadAdapterOperations).mockResolvedValue([] as never);
});

type Port = Record<string, unknown>;
const manifestWith = (port: Port) =>
  JSON.stringify({
    moduleId: 'authoring.d1',
    version: '1.0.0',
    displayName: 'D1',
    dataRequirements: [
      port,
      { id: 'in-fill', quantity: 'PumpFillage', requiredCapability: 'engineering.current', canonicalUnit: '%' },
    ],
  });
const minSpm = {
  id: 'in-min-spm',
  quantity: 'SetPoints:VFDMinSPM',
  alias: 'MinSpm',
  requiredCapability: 'engineering.setpoint',
  canonicalUnit: 'SPM',
};
const portsOf = (manifest: string) => (JSON.parse(manifest) as { dataRequirements: Port[] }).dataRequirements;

/** Feeds each edit back as the draft would, and can replace the draft as an undo or a revert to saved does. */
function Draft({
  initial,
  replacement,
  onEdit,
}: {
  initial: string;
  replacement: string;
  onEdit: (next: string) => void;
}) {
  const [manifest, setManifest] = useState(initial);
  return (
    <>
      <InputsEditor
        providerKey="foresite"
        externalSources={[]}
        manifest={manifest}
        hints={[]}
        onEdit={(next) => {
          onEdit(next);
          setManifest(next);
        }}
        onHint={vi.fn()}
      />
      <button type="button" onClick={() => setManifest(replacement)}>
        Replace the draft
      </button>
    </>
  );
}

const setpointCard = () => within(screen.getByText('MinSpm').closest('li') as HTMLElement);

it('points a setpoint input at another group and element, keeping its name, once the new place is complete', () => {
  const onEdit = vi.fn();
  const initial = manifestWith(minSpm);
  render(<Draft initial={initial} replacement={initial} onEdit={onEdit} />);
  const card = setpointCard();
  expect((card.getByRole('textbox', { name: /Group/ }) as HTMLInputElement).value).toBe('SetPoints');
  expect((card.getByRole('textbox', { name: /Element/ }) as HTMLInputElement).value).toBe('VFDMinSPM');
  expect((card.getByRole('textbox', { name: /Unit/ }) as HTMLInputElement).value).toBe('SPM');
  // A setpoint is stamped when read, so the age limit the server would refuse is not offered for it.
  expect(card.queryByRole('spinbutton', { name: /Maximum age/ })).toBeNull();

  fireEvent.change(card.getByRole('textbox', { name: /Group/ }), { target: { value: 'GLCtlParms' } });
  expect(onEdit).toHaveBeenCalledTimes(1);
  const moved = portsOf(onEdit.mock.calls[0][0] as string);
  expect(moved[0]).toMatchObject({ quantity: 'GLCtlParms:VFDMinSPM', alias: 'MinSpm', canonicalUnit: 'SPM' });
  expect(moved[1]).toMatchObject({ id: 'in-fill', quantity: 'PumpFillage' });

  // Half a setpoint never reaches the draft; the card says what it still reads.
  fireEvent.change(card.getByRole('textbox', { name: /Element/ }), { target: { value: '' } });
  expect(onEdit).toHaveBeenCalledTimes(1);
  expect(card.getByText(/Still reads GLCtlParms:VFDMinSPM in SPM/)).toBeTruthy();
  expect((card.getByRole('textbox', { name: /Group/ }) as HTMLInputElement).value).toBe('GLCtlParms');

  fireEvent.change(card.getByRole('textbox', { name: /Element/ }), { target: { value: 'SloSpeed' } });
  fireEvent.change(card.getByRole('spinbutton', { name: /Ordinal/ }), { target: { value: '1' } });
  expect(portsOf(onEdit.mock.calls.at(-1)?.[0] as string)[0]).toMatchObject({ quantity: 'GLCtlParms#1:SloSpeed' });
  expect(card.queryByText(/Still reads/)).toBeNull();
});

it('a change made elsewhere replaces what is typed in the card', () => {
  const initial = manifestWith(minSpm);
  const replacement = manifestWith({ ...minSpm, quantity: 'UNICO#0:UMINSPM', canonicalUnit: 'Hz' });
  render(<Draft initial={initial} replacement={replacement} onEdit={vi.fn()} />);
  fireEvent.change(setpointCard().getByRole('textbox', { name: /Element/ }), { target: { value: '' } });
  fireEvent.click(screen.getByRole('button', { name: 'Replace the draft' }));
  const card = setpointCard();
  expect((card.getByRole('textbox', { name: /Group/ }) as HTMLInputElement).value).toBe('UNICO');
  expect((card.getByRole('spinbutton', { name: /Ordinal/ }) as HTMLInputElement).value).toBe('0');
  expect((card.getByRole('textbox', { name: /Element/ }) as HTMLInputElement).value).toBe('UMINSPM');
  expect((card.getByRole('textbox', { name: /Unit/ }) as HTMLInputElement).value).toBe('Hz');
});

it('other inputs keep their age limit and offer no setpoint fields', () => {
  render(<Draft initial={manifestWith(minSpm)} replacement={manifestWith(minSpm)} onEdit={vi.fn()} />);
  const fill = within(screen.getByText('PumpFillage').closest('li') as HTMLElement);
  expect(fill.getByRole('spinbutton', { name: /Maximum age/ })).toBeTruthy();
  expect(fill.queryByRole('textbox', { name: /Group/ })).toBeNull();
});
