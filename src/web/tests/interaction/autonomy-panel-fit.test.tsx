import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ConfiguredLogicWorkspace } from '../../src/views/ConfiguredLogicWorkspace';
import type { AssetResponse, AssetTypeResponse, LogicModuleResponse } from '../../src/api/generated/v1/types.gen';
import type { VerifiedConfiguration } from '../../src/views/configuredLogicSetup';

// Verifies gap P214: the Autonomy policy panel must not appear as a dead control for a module that declares no
// commands, nor as a fully-interactive form when Autonomous execution is off for the deployment.
const assetId = '11111111-1111-4111-8111-111111111111';
const typeId = '22222222-2222-4222-8222-222222222222';
const configId = '33333333-3333-4333-8333-333333333333';
const revisionId = '44444444-4444-4444-8444-444444444444';
const assets: AssetResponse[] = [{ id: assetId, assetTypeId: typeId, name: 'Well 101', isActive: true }];
const assetTypes: AssetTypeResponse[] = [{ id: typeId, key: 'well', isActive: true }];
const baseManifest = { moduleId: 'sample', version: '1.0.0', executionProfile: 'ScheduledOneShot',
  assetRequirements: [], dataRequirements: [] };
const moduleWithoutCommands: LogicModuleResponse = { id: 'module-no-commands', moduleId: 'sample', version: '1.0.0',
  displayName: 'Observer only', isEnabled: true,
  manifestJson: JSON.stringify({ ...baseManifest, commandRequirements: [] }) };
const moduleWithCommands: LogicModuleResponse = { id: 'module-with-commands', moduleId: 'sample-cmd', version: '1.0.0',
  displayName: 'Choke adjuster', isEnabled: true,
  manifestJson: JSON.stringify({ ...baseManifest, moduleId: 'sample-cmd', commandRequirements: [{ command: 'SET_CHOKE' }] }) };
const policy = { configuredLogicId: configId, enabled: true, sinkKind: 'Simulator',
  limits: [{ command: 'SET_CHOKE', unit: '%', minimumValue: 10, maximumValue: 60 }],
  maxActionsPerWindow: 3, windowSeconds: 600, updatedBy: 'FIELD\\admin', updatedAtUtc: '2026-10-14T12:00:00Z',
  allowApprovedRecommendations: false };
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
const killSwitchResponse = (autonomousControlEnabled: boolean) =>
  response({ engaged: false, changedBy: null, changedAtUtc: null, reason: null, autonomousControlEnabled });

function configuration(module: LogicModuleResponse, mode: 'Recommendation' | 'Autonomous'): VerifiedConfiguration {
  return { id: configId, name: 'Field logic', activeRevisionId: revisionId, canManage: true, canRequestShadow: false,
    revisions: [{ id: revisionId, revisionNumber: 1, moduleId: module.moduleId, moduleVersion: module.version,
      moduleManifestJson: module.manifestJson, parametersJson: '{}', mode, status: 'Active',
      assetBindings: [{ role: 'well', assetId, parameterOverridesJson: '{}' }], dataBindings: [] }] };
}

function fixture(module: LogicModuleResponse, mode: 'Recommendation' | 'Autonomous', autonomousControlEnabled: boolean,
  storedPolicy: unknown = policy) {
  const detail = configuration(module, mode);
  const http = vi.fn(async (url: string) => {
    if (url === '/api/v1/configured-logic/' + configId) return response(detail);
    if (url === '/api/v1/control/policies/' + configId)
      return storedPolicy ? response(storedPolicy) : new Response(null, { status: 204 });
    if (url === '/api/v1/control/kill-switch') return killSwitchResponse(autonomousControlEnabled);
    return response({});
  });
  vi.stubGlobal('fetch', http);
  return http;
}

async function openWorkspace(module: LogicModuleResponse) {
  render(<ConfiguredLogicWorkspace selectedId={configId} canManage modules={[module]} assets={assets}
    assetTypes={assetTypes} onClose={vi.fn()} onChanged={async () => {}} canReadControl canManageControl />);
  await userEvent.click(await screen.findByRole('tab', { name: 'Revisions', exact: true }));
}

afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it('hides the Autonomy policy panel entirely for a module that declares no commands', async () => {
  fixture(moduleWithoutCommands, 'Recommendation', true);
  await openWorkspace(moduleWithoutCommands);
  await screen.findByText('Field logic');
  expect(screen.queryByRole('region', { name: 'Autonomy policy' })).toBeNull();
});

it('collapses the Autonomy policy panel with explanatory copy when Autonomous is off for the deployment', async () => {
  fixture(moduleWithCommands, 'Autonomous', false);
  await openWorkspace(moduleWithCommands);
  const panel = await screen.findByRole('region', { name: 'Autonomy policy' });
  expect(panel.textContent).toContain('Autonomous execution is currently disabled for this deployment');
  // No fully-interactive form: neither the permitted-commands list nor an edit action is shown.
  expect(screen.queryByText('SET_CHOKE')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Edit autonomy policy' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Create autonomy policy' })).toBeNull();
});

it('keeps the full interactive Autonomy policy panel when the module has commands and Autonomous is on', async () => {
  fixture(moduleWithCommands, 'Autonomous', true);
  await openWorkspace(moduleWithCommands);
  const panel = await screen.findByRole('region', { name: 'Autonomy policy' });
  expect(panel.textContent).toContain('SET_CHOKE');
  expect(screen.getByRole('button', { name: 'Edit autonomy policy' })).toBeTruthy();
  expect(screen.queryByText(/Autonomous execution is currently disabled/)).toBeNull();
});
