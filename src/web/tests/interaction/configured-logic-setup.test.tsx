import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { UnsavedChangesPrompt } from '../../src/components/UnsavedChangesPrompt';
import { ConfiguredLogicSetupPanel } from '../../src/views/ConfiguredLogicSetupPanel';
import { App } from '../../src/App';
import { ConfiguredLogicWorkspace } from '../../src/views/ConfiguredLogicWorkspace';
import type { AssetResponse, AssetTypeResponse, LogicModuleResponse } from '../../src/api/generated/v1/types.gen';
import type { VerifiedConfiguration } from '../../src/views/configuredLogicSetup';
const assetId = '11111111-1111-4111-8111-111111111111';
const typeId = '22222222-2222-4222-8222-222222222222';
const configId = '33333333-3333-4333-8333-333333333333';
const revisionId = '44444444-4444-4444-8444-444444444444';
const otherRevisionId = '55555555-5555-4555-8555-555555555555';
const manifest = {
  moduleId: 'sample',
  version: '1.0.0',
  executionProfile: 'ScheduledOneShot',
  assetRequirements: [{ role: 'well', minimumCount: 1, maximumCount: 1, requiredAssetTypeKey: 'well' }],
  dataRequirements: [{ id: 'fillage', assetRole: 'well', quantity: 'PumpFillage' }],
};
const module: LogicModuleResponse = {
  id: 'module',
  moduleId: manifest.moduleId,
  version: manifest.version,
  displayName: 'Approved Sample',
  isEnabled: true,
  manifestJson: JSON.stringify(manifest),
};
const assets: AssetResponse[] = [{ id: assetId, assetTypeId: typeId, name: 'Well 101', isActive: true }];
const types: AssetTypeResponse[] = [{ id: typeId, key: 'well', isActive: true }];
const draft: VerifiedConfiguration = {
  id: configId,
  name: 'Observer',
  activeRevisionId: null,
  canManage: true,
  canRequestShadow: false,
  revisions: [
    {
      id: revisionId,
      revisionNumber: 1,
      moduleId: 'sample',
      moduleVersion: '1.0.0',
      moduleManifestJson: module.manifestJson,
      parametersJson: '{}',
      mode: 'Shadow',
      status: 'Draft',
      assetBindings: [{ role: 'well', assetId, parameterOverridesJson: '{}' }],
      dataBindings: [
        {
          requirementId: 'fillage',
          assetId,
          providerId: 'provider-simulator',
          providerAssetExternalId: 'WELL-101',
          providerMappingJson: '{}',
        },
      ],
    },
  ],
};
const validated: VerifiedConfiguration = { ...draft, revisions: [{ ...draft.revisions[0], status: 'Validated' }] };
const active: VerifiedConfiguration = {
  ...draft,
  activeRevisionId: revisionId,
  revisions: [{ ...draft.revisions[0], status: 'Active' }],
};
/** The resolve-inputs answer: bindings for every readable input, and each input's readiness on each well. */
const resolution = (readiness: 'Ready' | 'NotReported' | 'Unsupported' = 'Ready', reasonCode: string | null = null) => ({
  dataBindings: readiness === 'Unsupported' ? [] : draft.revisions[0].dataBindings,
  inputs: [{ requirementId: 'fillage', assetId, readiness, reasonCode }],
});
const response = (value: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(value), { status });
const props = { modules: [module], assets, assetTypes: types, onSaved: vi.fn(), onCancel: vi.fn() };
beforeEach(() => {
  vi.clearAllMocks();
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
async function fill(user: ReturnType<typeof userEvent.setup>) {
  const original = globalThis.fetch;
  vi.stubGlobal('fetch', (url: string, init?: RequestInit) =>
    url === '/api/v1/configured-logic/resolve-inputs'
      ? Promise.resolve(response(resolution()))
      : original(url, init),
  );
  await user.type(screen.getByRole('textbox', { name: 'Configuration name' }), 'Observer');
  await user.selectOptions(
    screen.getByRole('combobox', { name: 'Approved module version' }),
    JSON.stringify(['sample', '1.0.0']),
  );
  await user.selectOptions(screen.getByRole('listbox', { name: 'Assets for well' }), assetId);
  await waitFor(() => expect(screen.queryByText('Checking data sources…')).toBeNull());
}
async function workspace(canManage = true, existingConfigurations: VerifiedConfiguration[] = []) {
  const view = render(
    <ConfiguredLogicWorkspace
      selectedId={configId}
      canManage={canManage}
      existingConfigurations={existingConfigurations}
      modules={[module]}
      assets={assets}
      assetTypes={types}
      onClose={vi.fn()}
      onChanged={async () => {}}
    />,
  );
  await userEvent.click(await screen.findByRole('tab', { name: 'Revisions', exact: true }));
  return view;
}
const schemaManifest = {
  ...manifest,
  description: 'Holds the pump near a target fillage.',
  parameterSchema: {
    type: 'object',
    required: ['targetFillage'],
    properties: {
      targetFillage: { type: 'number', minimum: 0, maximum: 100, title: 'Target fillage (%)' },
      mode: { type: 'string', enum: ['Hold', 'Trim'] },
    },
  },
};
const schemaModule: LogicModuleResponse = { ...module, manifestJson: JSON.stringify(schemaManifest) };
describe('Revision settings summary', () => {
  it('shows the saved settings of each revision with the module own labels', async () => {
    const withSettings = {
      ...draft,
      revisions: [
        {
          ...draft.revisions[0],
          moduleManifestJson: schemaModule.manifestJson,
          parametersJson: '{"targetFillage":75,"mode":"Trim"}',
        },
      ],
    };
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response(withSettings)),
    );
    await workspace();
    const list = await screen.findByLabelText('Settings used by this revision');
    expect(list.textContent).toContain('Target fillage');
    expect(list.textContent).toContain('75');
    expect(list.textContent).toContain('Trim');
  });
  it('shows pinned View provenance even when a revision has no parameter settings', async () => {
    const withView = {
      ...draft,
      revisions: [
        {
          ...draft.revisions[0],
          view: {
            viewId: otherRevisionId,
            connectionId: typeId,
            revision: 7,
            role: 'well',
          },
        },
      ],
    };
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response(withView)),
    );
    await workspace();
    const summary = await screen.findByLabelText('Settings used by this revision');
    expect(summary.textContent).toContain('View revision 7 · 1 selected wells');
    expect(summary.textContent).toContain('Runs follow the view. Save again to include new wells.');
  });
  it('shows nothing when a revision has no settings', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response(draft)),
    );
    await workspace();
    await screen.findByText('Targets (1)');
    expect(screen.queryByLabelText('Settings used by this revision')).toBeNull();
  });
});
describe('Module settings form', () => {
  it('shows typed fields and the description, validates, and sends the built JSON', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async (_url: string, init?: RequestInit) =>
      response(
        {
          ...draft,
          revisions: [
            {
              ...draft.revisions[0],
              moduleManifestJson: schemaModule.manifestJson,
              parametersJson: '{"targetFillage":75,"mode":"Trim"}',
            },
          ],
        },
        init?.method === 'POST' ? 201 : 200,
      ),
    );
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} modules={[schemaModule]} />);
    await fill(user);
    expect(screen.queryByRole('textbox', { name: 'Parameters (JSON object)' })).toBeNull();
    expect(screen.getByText(/Holds the pump near a target fillage/)).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(screen.getByText('This detail is required.')).toBeTruthy();
    expect(http).not.toHaveBeenCalled();
    await user.type(screen.getByRole('textbox', { name: 'Target fillage (%)' }), '150');
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(screen.getByText('This is above the allowed maximum.')).toBeTruthy();
    await user.clear(screen.getByRole('textbox', { name: 'Target fillage (%)' }));
    await user.type(screen.getByRole('textbox', { name: 'Target fillage (%)' }), '75');
    await user.selectOptions(screen.getByRole('combobox', { name: /^Mode Optional$/ }), 'Trim');
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(http).toHaveBeenCalled());
    expect(JSON.parse(http.mock.calls[0][1]?.body as string).parametersJson).toBe('{"targetFillage":75,"mode":"Trim"}');
  });
  it('lets the person switch to JSON, carrying their values across', async () => {
    const user = userEvent.setup();
    vi.stubGlobal('fetch', vi.fn());
    render(<ConfiguredLogicSetupPanel {...props} modules={[schemaModule]} />);
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    await user.type(screen.getByRole('textbox', { name: 'Target fillage (%)' }), '60');
    await user.click(screen.getAllByRole('button', { name: 'Edit JSON' })[0]);
    expect((screen.getByRole('textbox', { name: 'Parameters (JSON object)' }) as HTMLTextAreaElement).value).toBe(
      '{"targetFillage":60}',
    );
  });
});
describe('Configured logic setup journey', () => {
  it('uses keyboard navigation, saves raw JSON once, verifies persistence and reports the Draft', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async (_url: string, init?: RequestInit) =>
      response(draft, init?.method === 'POST' ? 201 : 200),
    );
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} />);
    await user.tab();
    // Step 1 is choosing the logic, so it is first in keyboard order.
    expect(document.activeElement).toBe(screen.getByRole('combobox', { name: 'Approved module version' }));
    await fill(user);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(props.onSaved).toHaveBeenCalledWith(draft));
    expect(http).toHaveBeenCalledTimes(2);
    const body = JSON.parse(http.mock.calls[0][1]?.body as string);
    expect(body.moduleManifestJson).toBe(module.manifestJson);
    expect(body.assetBindings[0]).toEqual({ role: 'well', assetId, parameterOverridesJson: '{}' });
    expect(body.schedule).toBeUndefined();
    expect(body.parametersJson).toBe('{}');
  });
  it('excludes disabled modules, inactive Assets and wrong Asset types', async () => {
    const user = userEvent.setup();
    vi.stubGlobal('fetch', vi.fn());
    render(
      <ConfiguredLogicSetupPanel
        {...props}
        modules={[module, { ...module, id: 'disabled', isEnabled: false, displayName: 'Untrusted' }]}
        assets={[
          ...assets,
          { id: otherRevisionId, isActive: false, assetTypeId: typeId, name: 'Inactive' },
          { id: revisionId, isActive: true, assetTypeId: 'tank-type', name: 'Tank' },
        ]}
      />,
    );
    expect(screen.queryByRole('option', { name: /Untrusted/ })).toBeNull();
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    expect(screen.queryByRole('option', { name: /Inactive|Tank/ })).toBeNull();
    expect(screen.getByRole('option', { name: /Well 101/ })).toBeTruthy();
  });
  it('shows an actionable empty catalog without allowing submission', () => {
    render(<ConfiguredLogicSetupPanel {...props} modules={[]} />);
    expect(screen.getByRole('status').textContent).toContain('No approved');
    expect(screen.getByRole('button', { name: 'Save draft' })).toHaveProperty('disabled', true);
  });
  it('rejects invalid parameter objects and missing role bindings locally', async () => {
    const user = userEvent.setup();
    const http = vi.fn();
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByText('Settings', { exact: true }));
    await user.clear(screen.getByRole('textbox', { name: 'Parameters (JSON object)' }));
    await user.click(screen.getByRole('textbox', { name: 'Parameters (JSON object)' }));
    await user.paste('[1]');
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(screen.getByRole('alert').textContent).toContain('Check the configuration name');
    expect(http).not.toHaveBeenCalled();
  });
  it('preserves duplicate properties so authoritative validation can reject them', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async () => response({ code: 'VALIDATION_FAILED', detail: 'secret' }, 400));
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByText('Settings', { exact: true }));
    const field = screen.getByRole('textbox', { name: 'Parameters (JSON object)' });
    await user.clear(field);
    await user.click(field);
    await user.paste('{"x":1,"x":2}');
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(JSON.parse(http.mock.calls[0][1]?.body as string).parametersJson).toBe('{"x":1,"x":2}');
    expect(screen.getByRole('alert').textContent).toContain('VALIDATION_FAILED');
    expect(screen.getByRole('alert').textContent).not.toContain('secret');
  });
  it('blocks blind retry after a lost write response', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async () => {
      throw new TypeError('network');
    });
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(screen.getByRole('alert').textContent).toContain('outcome is unknown');
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(http).toHaveBeenCalledTimes(1);
    expect(props.onSaved).not.toHaveBeenCalled();
  });
  it('distinguishes committed creation with failed scoped readback', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async (_url: string, init?: RequestInit) =>
      init?.method === 'POST' ? response(draft, 201) : response({}, 403),
    );
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', expect.stringContaining('server accepted'));
    expect(props.onSaved).not.toHaveBeenCalled();
  });
  async function choose(user: ReturnType<typeof userEvent.setup>, chosen: LogicModuleResponse = module) {
    await user.type(screen.getByRole('textbox', { name: 'Configuration name' }), 'Observer');
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify([chosen.moduleId, chosen.version]),
    );
    await user.selectOptions(screen.getByRole('listbox', { name: 'Assets for well' }), assetId);
  }
  it('names the input and well when a required input is never reported for the well type, and blocks saving (P226, P241)', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) =>
        url === '/api/v1/configured-logic/resolve-inputs'
          ? response(resolution('Unsupported', 'GUIDED_LIVE_WELL_TYPE_UNSUPPORTED'))
          : response(draft),
      ),
    );
    render(<ConfiguredLogicSetupPanel {...props} />);
    await choose(user);
    const alert = await screen.findByText(/never reports PumpFillage/);
    expect(alert.textContent).toContain('Well 101');
    expect(screen.getByRole('button', { name: 'Save draft' })).toHaveProperty('disabled', true);
  });
  it('names the input when it cannot be read for any other reason, without reflecting server text', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) =>
        url === '/api/v1/configured-logic/resolve-inputs'
          ? response(resolution('Unsupported', 'GUIDED_LIVE_ADAPTER_MISMATCH'))
          : response(draft),
      ),
    );
    render(<ConfiguredLogicSetupPanel {...props} />);
    await choose(user);
    expect(await screen.findByText(/PumpFillage can’t be read from Well 101/)).toBeTruthy();
    expect(screen.queryByText(/GUIDED_LIVE_ADAPTER_MISMATCH/)).toBeNull();
    expect(screen.getByRole('button', { name: 'Save draft' })).toHaveProperty('disabled', true);
  });
  it('accepts an optional input the well never reports, says so by name, and keeps it bound (P241)', async () => {
    const user = userEvent.setup();
    const optional = {
      ...manifest,
      moduleId: 'optional',
      dataRequirements: [{ id: 'fillage', assetRole: 'well', quantity: 'MotorAmps', alias: 'Amps', required: false }],
    };
    const optionalModule: LogicModuleResponse = {
      ...module, id: 'optional-module', moduleId: 'optional', manifestJson: JSON.stringify(optional),
    };
    const http = vi.fn(async (url: string, init?: RequestInit) =>
      url === '/api/v1/configured-logic/resolve-inputs'
        ? response(resolution('NotReported', 'GUIDED_LIVE_WELL_TYPE_UNSUPPORTED'))
        : response({ ...draft, revisions: [{ ...draft.revisions[0], moduleId: 'optional', moduleManifestJson: optionalModule.manifestJson }] },
          init?.method === 'POST' ? 201 : 200),
    );
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} modules={[optionalModule]} />);
    await choose(user, optionalModule);
    const note = await screen.findByText(/doesn’t report Amps, so runs there will go ahead without it/);
    expect(note.textContent).toContain('Well 101');
    expect(screen.queryByText(/never reports|can’t be read from|could not be resolved/)).toBeNull();
    const save = screen.getByRole('button', { name: 'Save draft' });
    expect(save).toHaveProperty('disabled', false);
    await user.click(save);
    await waitFor(() => expect(props.onSaved).toHaveBeenCalled());
    const created = http.mock.calls.find(([url, init]) => url === '/api/v1/configured-logic' && init?.method === 'POST');
    expect(JSON.parse(created?.[1]?.body as string).dataBindings).toEqual([
      { requirementId: 'fillage', assetId, providerId: 'provider-simulator', providerAssetExternalId: 'WELL-101', providerMappingJson: '{}' },
    ]);
  });
  it('refuses a resolution it does not recognise instead of guessing', async () => {
    const user = userEvent.setup();
    for (const bad of [
      draft.revisions[0].dataBindings,
      { dataBindings: [], inputs: [{ requirementId: 'fillage', assetId, readiness: 'Maybe', reasonCode: null }] },
      { dataBindings: [], inputs: [{ requirementId: 'fillage', assetId, readiness: 'Unsupported', reasonCode: 'secret adapter detail' }] },
      { dataBindings: draft.revisions[0].dataBindings, inputs: [{ requirementId: 'fillage', assetId, readiness: 'Unsupported', reasonCode: 'GUIDED_LIVE_WELL_TYPE_UNSUPPORTED' }] },
    ]) {
      vi.stubGlobal(
        'fetch',
        vi.fn(async (url: string) => (url === '/api/v1/configured-logic/resolve-inputs' ? response(bad) : response(draft))),
      );
      const view = render(<ConfiguredLogicSetupPanel {...props} />);
      await choose(user);
      expect(await screen.findByText(/Some inputs could not be resolved/)).toBeTruthy();
      expect(screen.queryByText(/secret adapter detail/)).toBeNull();
      expect(screen.getByRole('button', { name: 'Save draft' })).toHaveProperty('disabled', true);
      view.unmount();
    }
  });
  it('aborts stale form requests on unmount without publishing a result', async () => {
    const user = userEvent.setup();
    let resolve!: (r: Response) => void;
    let signal: AbortSignal | undefined;
    vi.stubGlobal(
      'fetch',
      vi.fn((_url, init) => {
        signal = init?.signal;
        return new Promise<Response>((r) => {
          resolve = r;
        });
      }),
    );
    const view = render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    view.unmount();
    expect(signal?.aborted).toBe(true);
    await act(async () => {
      resolve(response(draft, 201));
    });
    expect(props.onSaved).not.toHaveBeenCalled();
  });
  it('validates then separately confirms activation with the reviewed active-revision token', async () => {
    const user = userEvent.setup();
    let current = draft;
    const http = vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        current = url.endsWith('/validate') ? validated : active;
        return response(current.revisions[0]);
      }
      return response(current);
    });
    vi.stubGlobal('fetch', http);
    await workspace();
    await user.click(await screen.findByRole('button', { name: 'Validate revision 1' }));
    expect(await screen.findByRole('status')).toHaveProperty(
      'textContent',
      expect.stringContaining('validated and verified'),
    );
    await user.click(screen.getByRole('button', { name: 'Review activation of revision 1' }));
    expect(screen.getByRole('heading', { name: 'Activate revision 1 in shadow mode?' })).toBe(document.activeElement);
    expect(screen.getByText(/sends nothing to the equipment/)).toBeTruthy();
    expect(screen.getByText('Assets in scope: 1')).toBeTruthy();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(http.mock.calls.filter((c) => c[1]?.method === 'POST')).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: 'Activate reviewed revision' }));
    await waitFor(() =>
      expect(screen.getByRole('status').textContent).toContain('activated and verified in shadow mode'),
    );
    expect(http.mock.calls.find((c) => c[0].endsWith('/activate'))?.[1]?.headers).toEqual({ 'If-Match': '"none"' });
  });
  async function reviewActivation(mode: 'Recommendation' | 'Autonomous') {
    const revision = { ...validated.revisions[0], mode };
    let current: VerifiedConfiguration = { ...validated, revisions: [revision] };
    const http = vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === 'POST' && url.endsWith('/activate')) {
        current = { ...current, activeRevisionId: revisionId, revisions: [{ ...revision, status: 'Active' }] };
        return response(current.revisions[0]);
      }
      return response(current);
    });
    vi.stubGlobal('fetch', http);
    await workspace();
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Review activation of revision 1' }));
    return { user, http };
  }
  it('names Recommendation mode and its approval step before activation', async () => {
    const { user } = await reviewActivation('Recommendation');
    expect(screen.getByRole('heading', { name: 'Activate revision 1 in recommendation mode?' })).toBeTruthy();
    expect(screen.getByText(/approves it before anything reaches the equipment/)).toBeTruthy();
    expect(screen.queryByText(/shadow mode/)).toBeNull();
    expect(screen.queryByRole('checkbox')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Activate reviewed revision' }));
    await waitFor(() =>
      expect(screen.getByRole('status').textContent).toContain('activated and verified in recommendation mode'),
    );
  });
  it('requires an explicit acknowledgment before activating an Autonomous revision', async () => {
    const { user, http } = await reviewActivation('Autonomous');
    expect(screen.getByRole('heading', { name: 'Activate revision 1 in autonomous mode?' })).toBeTruthy();
    expect(screen.getByText(/without approval/)).toBeTruthy();
    const activate = screen.getByRole('button', { name: 'Activate reviewed revision' });
    expect(activate).toHaveProperty('disabled', true);
    await user.click(activate);
    expect(http.mock.calls.some((c) => c[1]?.method === 'POST')).toBe(false);
    await user.click(screen.getByRole('checkbox', { name: /can change equipment set points/ }));
    expect(activate).toHaveProperty('disabled', false);
    await user.click(activate);
    await waitFor(() =>
      expect(screen.getByRole('status').textContent).toContain('activated and verified in autonomous mode'),
    );
    expect(http.mock.calls.filter((c) => c[0].endsWith('/activate'))).toHaveLength(1);
  });
  it('locks conflicting activation until an explicit persisted reload and never auto-retries', async () => {
    const user = userEvent.setup();
    let drift = false;
    const http = vi.fn(async (_url: string, init?: RequestInit) => {
      if (init?.method === 'POST') {
        drift = true;
        return response({ code: 'CONFIGURED_LOGIC_REVISION_CONFLICT' }, 409);
      }
      return response(
        drift
          ? {
              ...validated,
              activeRevisionId: otherRevisionId,
              revisions: [...validated.revisions, { ...active.revisions[0], id: otherRevisionId, revisionNumber: 2 }],
            }
          : validated,
      );
    });
    vi.stubGlobal('fetch', http);
    await workspace();
    await user.click(await screen.findByRole('button', { name: 'Review activation of revision 1' }));
    await user.click(screen.getByRole('button', { name: 'Activate reviewed revision' }));
    expect(await screen.findByRole('alert')).toHaveProperty(
      'textContent',
      expect.stringContaining('configuration changed'),
    );
    expect(screen.getByRole('button', { name: 'Review activation of revision 1' })).toHaveProperty('disabled', true);
    await user.click(screen.getByRole('button', { name: 'Reload persisted revisions' }));
    expect(await screen.findByRole('status')).toHaveProperty('textContent', expect.stringContaining('refreshed'));
    expect(http.mock.calls.filter((c) => c[1]?.method === 'POST')).toHaveLength(1);
  });
  it('says in the activation panel which configuration already runs the module on these assets (gap 78)', async () => {
    const revision = { ...validated.revisions[0], mode: 'Recommendation' as const };
    const owner = {
      ...active,
      id: 'owner-config',
      name: 'Fillage guard',
      revisions: [{ ...active.revisions[0], mode: 'Recommendation' as const, status: 'Active' as const }],
    };
    const http = vi.fn<typeof fetch>(async () => response({ ...validated, revisions: [revision] }));
    vi.stubGlobal('fetch', http);
    await workspace(true, [owner]);
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Review activation of revision 1' }));
    expect(screen.getByText(/"Fillage guard" already runs this module on these assets/)).toBeTruthy();
    expect(screen.getByText(/add this revision to it/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Activate reviewed revision' })).toHaveProperty('disabled', true);
    expect(http.mock.calls.some((c) => c[1]?.method === 'POST')).toBe(false);
  });
  it('explains a refused activation the server attributes to an overlap and keeps the page usable', async () => {
    const user = userEvent.setup();
    const revision = { ...validated.revisions[0], mode: 'Recommendation' as const };
    const http = vi.fn(async (_url: string, init?: RequestInit) =>
      init?.method === 'POST'
        ? response({ code: 'CONFIGURED_LOGIC_ASSET_OVERLAP' }, 409)
        : response({ ...validated, revisions: [revision] }),
    );
    vi.stubGlobal('fetch', http);
    await workspace();
    await user.click(await screen.findByRole('button', { name: 'Review activation of revision 1' }));
    await user.click(screen.getByRole('button', { name: 'Activate reviewed revision' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('Not activated');
    expect(alert.textContent).not.toContain('configuration changed');
    expect(screen.getByRole('button', { name: 'Review activation of revision 1' })).toHaveProperty('disabled', false);
  });
  it('clears detail on denied validation and removes all mutation actions', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async (_url: string, init?: RequestInit) =>
        init?.method === 'POST' ? response({}, 403) : response(draft),
      ),
    );
    await workspace();
    await user.click(await screen.findByRole('button', { name: 'Validate revision 1' }));
    expect(await screen.findByRole('alert')).toHaveProperty(
      'textContent',
      expect.stringContaining('Access is unavailable'),
    );
    expect(screen.queryByText('Observer')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Validate revision 1' })).toBeNull();
  });
  it('lets readers inspect metadata but offers no editing or lifecycle mutations', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response(draft)),
    );
    await workspace(false);
    expect(screen.queryByRole('button', { name: 'Copy revision 1' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Validate revision 1' })).toBeNull();
  });
  it('copies immutable content into a new revision without editing the existing receipt', async () => {
    const user = userEvent.setup();
    const http = vi.fn(async (_url: string, init?: RequestInit) =>
      init?.method === 'POST'
        ? response({ ...draft.revisions[0], id: otherRevisionId, revisionNumber: 2 }, 201)
        : response({
            ...draft,
            revisions: [...draft.revisions, { ...draft.revisions[0], id: otherRevisionId, revisionNumber: 2 }],
          }),
    );
    vi.stubGlobal('fetch', http);
    render(<ConfiguredLogicSetupPanel {...props} configuration={draft} revision={draft.revisions[0]} />);
    expect(screen.getByRole('textbox', { name: 'Configuration name' })).toHaveProperty('disabled', true);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(props.onSaved).toHaveBeenCalled());
    expect(http.mock.calls[0][0]).toBe('/api/v1/configured-logic/' + configId + '/revisions');
    expect(draft.revisions).toHaveLength(1);
  });
  it('rejects a readback with changed immutable bindings instead of enabling validation', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async (_url: string, init?: RequestInit) =>
        init?.method === 'POST'
          ? response(draft, 201)
          : response({ ...draft, revisions: [{ ...draft.revisions[0], parametersJson: '{"changed":true}' }] }),
      ),
    );
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', expect.stringContaining('server accepted'));
    expect(props.onSaved).not.toHaveBeenCalled();
  });
  it('offers schedule date and time pickers without requiring UTC text', async () => {
    const user = userEvent.setup();
    vi.stubGlobal('fetch', vi.fn());
    render(<ConfiguredLogicSetupPanel {...props} />);
    await fill(user);
    await user.selectOptions(screen.getByRole('combobox', { name: 'Run this logic' }), 'scheduled');
    expect(screen.getByLabelText(/^Start date/)).toHaveProperty('type', 'date');
    expect(screen.getByLabelText(/^Start time/)).toHaveProperty('type', 'time');
    expect(screen.queryByRole('textbox', { name: /timestamp.*UTC/i })).toBeNull();
    await user.click(screen.getByRole('checkbox', { name: 'Set an end date Optional' }));
    expect(screen.getByLabelText(/^End date/)).toHaveProperty('type', 'date');
  });
  it('clears the draft and selected configuration when the same user loses scope in the real App', async () => {
    window.location.hash = '#logic';
    let revoked = false;
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        const value =
          url === '/api/v1/security/me'
            ? {
                userId: otherRevisionId,
                identityName: 'FIELD\\engineer',
                isActive: true,
                roles: ['Engineer'],
                permissions: ['assets.read', 'logic.read', 'configured-logic.read', 'configured-logic.manage'],
                assetScopeIds: revoked ? [] : [assetId],
              }
            : url === '/api/v1/configured-logic/capabilities'
              ? { canManage: !revoked }
              : url.startsWith('/api/v1/configured-logic?')
                ? revoked
                  ? []
                  : [draft]
                : url.startsWith('/api/v1/logic-modules')
                  ? [module]
                  : url.startsWith('/api/v1/asset-types')
                    ? types
                    : url.startsWith('/api/v1/assets?')
                      ? revoked
                        ? []
                        : assets
                      : url.startsWith('/api/v1/assets/capabilities')
                        ? {}
                        : url.startsWith('/api/v1/system/health')
                          ? {}
                          : [];
        return response(value);
      }),
    );
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole('button', { name: 'Configure logic' }));
    await user.type(screen.getByRole('textbox', { name: 'Configuration name' }), 'Sensitive draft');
    revoked = true;
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(screen.queryByDisplayValue('Sensitive draft')).toBeNull());
    expect(screen.queryByRole('region', { name: 'Configured logic setup' })).toBeNull();
    window.location.hash = '';
  });

  it('uses resource capabilities after refresh without inferring them from coarse session hints', async () => {
    window.location.hash = '#logic';
    let recover = false;
    const http = vi.fn(async (url: string) =>
      response(
        url === '/api/v1/security/me'
          ? {
              userId: otherRevisionId,
              identityName: 'FIELD\\engineer',
              isActive: true,
              permissions: ['assets.read', 'logic.read', 'configured-logic.read', 'configured-logic.manage'],
            }
          : url.startsWith('/api/v1/configured-logic?')
            ? [{ ...draft, canManage: recover }]
            : url === '/api/v1/configured-logic/' + configId
              ? { ...draft, canManage: recover }
              : url.startsWith('/api/v1/logic-modules')
                ? [module]
                : url.startsWith('/api/v1/asset-types')
                  ? types
                  : url.startsWith('/api/v1/assets?')
                    ? assets
                    : {},
      ),
    );
    vi.stubGlobal('fetch', http);
    const user = userEvent.setup();
    render(<App />);
    await user.click(await screen.findByRole('button', { name: 'Inspect revisions of Observer' }));
    await screen.findByRole('tab', { name: 'Revisions', exact: true });
    await user.click(screen.getByRole('tab', { name: 'Revisions', exact: true }));
    expect(screen.queryByRole('button', { name: 'Copy revision 1' })).toBeNull();
    recover = true;
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    await user.click(screen.getByRole('button', { name: 'Reload persisted revisions' }));
    await screen.findByRole('button', { name: 'Copy revision 1' });
    expect(http.mock.calls.some(([url]) => url === '/api/v1/configured-logic/capabilities')).toBe(false);
    window.location.hash = '';
  });

  it('deletes a non-sole Draft revision after confirmation and keeps the configuration open', async () => {
    const user = userEvent.setup();
    const withTwo = {
      ...draft,
      revisions: [draft.revisions[0], { ...draft.revisions[0], id: otherRevisionId, revisionNumber: 2 }],
    };
    let current: VerifiedConfiguration = withTwo;
    const http = vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === 'DELETE') {
        current = withTwo;
        return response(null, 204);
      }
      return response(current);
    });
    vi.stubGlobal('fetch', http);
    await workspace();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Saved revision' }), revisionId);
    await user.click(await screen.findByRole('button', { name: 'Delete revision 1' }));
    expect(screen.getByRole('heading', { name: 'Delete revision 1?' })).toBeTruthy();
    expect(screen.queryByText(/only revision/)).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Delete draft revision' }));
    await waitFor(() =>
      expect(screen.getByRole('status').textContent).toContain('Draft revision deleted and verified'),
    );
    expect(http.mock.calls.find((c) => c[1]?.method === 'DELETE')?.[0]).toBe(
      '/api/v1/configured-logic/' + configId + '/revisions/' + revisionId,
    );
    expect(http.mock.calls.find((c) => c[1]?.method === 'DELETE')?.[1]?.headers).toEqual({ 'If-Match': '"0"' });
    expect(screen.getByText('Observer')).toBeTruthy();
  });
  it('closes the workspace after deleting the sole remaining Draft revision', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const onChanged = vi.fn(async () => {});
    let deleted = false;
    const http = vi.fn(async (_url: string, init?: RequestInit) => {
      if (init?.method === 'DELETE') {
        deleted = true;
        return response(null, 204);
      }
      return deleted ? response({}, 404) : response(draft);
    });
    vi.stubGlobal('fetch', http);
    render(
      <ConfiguredLogicWorkspace
        selectedId={configId}
        canManage
        modules={[module]}
        assets={assets}
        assetTypes={types}
        onClose={onClose}
        onChanged={onChanged}
      />,
    );
    await userEvent.click(await screen.findByRole('tab', { name: 'Revisions', exact: true }));
    await user.click(await screen.findByRole('button', { name: 'Delete revision 1' }));
    expect(screen.getByText(/only revision/)).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'Delete draft revision' }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(onChanged).toHaveBeenCalled();
  });
});

describe('Unsaved-changes guard', () => {
  const goTo = async (hash: string) => {
    await act(async () => {
      window.location.hash = hash;
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
  };
  const leaveQuestion = () => screen.queryByRole('heading', { name: 'Leave without saving?' });
  const open = () => {
    window.location.hash = '#logic';
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response([])),
    );
    render(
      <>
        <UnsavedChangesPrompt />
        <ConfiguredLogicSetupPanel {...props} />
      </>,
    );
  };

  it('does not ask after only choosing a module, which fills in defaults rather than entering work', async () => {
    open();
    await userEvent.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    await goTo('#assets');
    expect(leaveQuestion()).toBeNull();
  });

  it('asks once a field has been changed and puts the address back', async () => {
    open();
    await userEvent.type(screen.getByRole('textbox', { name: 'Configuration name' }), 'Observer');
    await goTo('#assets');
    expect(leaveQuestion()).toBeTruthy();
    await waitFor(() => expect(window.location.hash).toBe('#logic'));
  });
});
describe('Setup guidance', () => {
  it('says what to do before a module is chosen and gives mode advice only beyond shadow', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response([])),
    );
    const user = userEvent.setup();
    render(<ConfiguredLogicSetupPanel {...props} />);
    expect(screen.getByText('Choose the logic first to see which assets it needs.')).toBeTruthy();
    expect(screen.queryByText(/Start in shadow, move to recommendation/)).toBeNull();
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    expect(screen.queryByText('Choose the logic first to see which assets it needs.')).toBeNull();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Run mode' }), 'Recommendation');
    expect(screen.getByText(/Start in shadow, move to recommendation/)).toBeTruthy();
  });
});
describe('Asset overlap warning', () => {
  const owner = {
    ...active,
    id: 'owner-config',
    name: 'Fillage guard',
    revisions: [{ ...active.revisions[0], mode: 'Recommendation' as const, status: 'Active' as const }],
  };
  it('warns in Recommendation or Autonomous mode when the Asset already runs the module Active elsewhere, but not in Shadow', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response([])),
    );
    render(<ConfiguredLogicSetupPanel {...props} existingConfigurations={[owner]} />);
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    await user.selectOptions(screen.getByRole('listbox', { name: 'Assets for well' }), assetId);
    expect(screen.queryByText(/already runs this module/)).toBeNull();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Run mode' }), 'Recommendation');
    expect(screen.getByText(/"Fillage guard" already runs this module/)).toBeTruthy();
    expect(screen.getByText(/Recommendation or autonomous activation stays blocked/)).toBeTruthy();
  });
  it('does not warn about its own configuration, a Shadow owner, or an unrelated Asset', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => response([])),
    );
    const shadowOwner = {
      ...owner,
      id: 'shadow-owner',
      revisions: [{ ...owner.revisions[0], mode: 'Shadow' as const }],
    };
    render(
      <ConfiguredLogicSetupPanel {...props} configuration={owner} existingConfigurations={[owner, shadowOwner]} />,
    );
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Approved module version' }),
      JSON.stringify(['sample', '1.0.0']),
    );
    await user.selectOptions(screen.getByRole('listbox', { name: 'Assets for well' }), assetId);
    await user.selectOptions(screen.getByRole('combobox', { name: 'Run mode' }), 'Recommendation');
    expect(screen.queryByText(/already runs this module/)).toBeNull();
  });
});
