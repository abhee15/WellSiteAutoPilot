import http from 'node:http';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { readFileSync } from 'node:fs';
import { checkResponse, loadSpec } from './mock-contract.mjs';

// Built-in roles come straight from the server source, so the preview always shows what each role really gets.
// Pick one with a `persona` cookie (Admin, Engineer, Operator); the default is the original all-access preview user.
const securityDir = new URL('../../src/server/WellSiteAutoPilot.Application/Security/', import.meta.url);
const permissionConstants = new Map([...readFileSync(new URL('WellSitePermissions.cs', securityDir), 'utf8')
  .matchAll(/public const string (\w+) = "([^"]+)";/g)].map(m => [m[1], m[2]]));
const roleMap = readFileSync(new URL('RolePermissionMap.cs', securityDir), 'utf8');
function permissionsForRole(role) {
  if (role === 'Admin') return [...permissionConstants.values()];
  const start = roleMap.indexOf(`[ApplicationRole.${role}]`);
  const end = roleMap.indexOf('StringComparer.Ordinal', start);
  return [...roleMap.slice(start, end).matchAll(/WellSitePermissions\.(\w+)/g)].map(m => permissionConstants.get(m[1]));
}
const personaOf = req => /(?:^|;\s*)persona=([^;]+)/.exec(req.headers.cookie ?? '')?.[1] ?? null;
const personaPermissions = persona => persona === null ? null
  : persona === 'None' ? [] : permissionsForRole(persona);
// What the real server demands before answering; a request without it is a 403, which the page must handle.
const needs = [
  [/^\/api\/v1\/executions/, 'executions.read'], [/^\/api\/v1\/logic-modules/, 'logic.read'],
  [/^\/api\/v1\/configured-logic/, 'configured-logic.read'], [/^\/api\/v1\/recommendations/, 'recommendations.read'],
  [/^\/api\/v1\/(assets|asset-types)/, 'assets.read'], [/^\/api\/v1\/connections/, 'connections.read'],
  [/^\/api\/v1\/guided-module-(drafts|samples)/, 'logic.authoring.manage'],
  [/^\/api\/v1\/security\/(users|roles|role-permissions|grants|groups|directory|directories|audit-events|assets)/, 'security.manage'],
];

const dist = process.argv[2];
const port = Number(process.argv[3] ?? 5199);
const id = n => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const now = Date.now();
const iso = minutes => new Date(now - minutes * 60_000).toISOString();

const typeWell = id(1), typePad = id(2);
const assets = [
  { id: id(10), assetTypeId: typePad, name: 'Permian Pad 7', parentAssetId: null, attributeValuesJson: '{}', isActive: true, createdAtUtc: iso(9000), ownerConnectionId: null },
  { id: id(11), assetTypeId: typeWell, name: 'Well 7-12H', parentAssetId: id(10), attributeValuesJson: '{"liftType":"ESP"}', isActive: true, createdAtUtc: iso(8000), ownerConnectionId: null },
  { id: id(12), assetTypeId: typeWell, name: 'Well 7-14H', parentAssetId: id(10), attributeValuesJson: '{"liftType":"Gas lift"}', isActive: true, createdAtUtc: iso(7000), ownerConnectionId: null },
  { id: id(13), assetTypeId: typeWell, name: 'Well 3-02', parentAssetId: null, attributeValuesJson: '{}', isActive: false, createdAtUtc: iso(6000), ownerConnectionId: null },
];
const espManifest = { moduleId: 'esp-frequency-optimizer', version: '1.2.0',
      executionProfile: 'ScheduledOneShot', description: 'Keeps an ESP near its best operating frequency.',
      assetRequirements: [{ role: 'well', minimumCount: 1, maximumCount: 1, requiredAssetTypeKey: 'well' }], dataRequirements: [],
      parameterSchema: { type: 'object', required: ['targetFrequencyHz'], properties: {
        targetFrequencyHz: { type: 'number', minimum: 30, maximum: 70, title: 'Target frequency (Hz)', description: 'Where the optimizer aims.' },
        mode: { type: 'string', enum: ['Hold', 'Trim'] }, allowIncrease: { type: 'boolean' } } } };
const exec = (n, mode, status, result, minutes, asset) => ({
  executionId: id(100 + n), logicInstanceId: id(500), moduleId: 'esp-frequency-optimizer', moduleVersion: '1.2.0',
  configurationRevisionId: id(300), assetId: asset, assetExternalId: null, quantity: null, requestContractVersion: 2,
  trigger: 'Scheduled', scheduledForUtc: iso(minutes), mode, status, correlationId: `corr-${n}`,
  requestedAtUtc: iso(minutes), startedAtUtc: iso(minutes - 0.1), completedAtUtc: status === 'Completed' ? iso(minutes - 0.3) : null,
  resultCode: result, failureCode: status === 'Failed' ? 'PROVIDER_TIMEOUT' : null, outputJson: '{}',
  assetIds: [asset], provenance: null,
});
const espSchedule = { enabled: true, cadenceSeconds: 3600, every: 1, unit: 'Hours', startAtUtc: iso(3000), timeZoneId: 'America/Chicago',
  skipMissingMonthDay: false, endAtUtc: null };
const configuredDetail = { id: id(500), name: 'ESP frequency — Permian Pad 7', activeRevisionId: id(300), canManage: true, canRequestShadow: true,
  effectiveSchedule: espSchedule, belowMinimum: false,
  createdAtUtc: iso(5000), nextRunAtUtc: new Date(now + 1800000).toISOString(), revisions: [{ id: id(300), revisionNumber: 2, draftVersion: 0, validatedAtUtc: iso(3000), activatedAtUtc: iso(3000), moduleId: 'esp-frequency-optimizer', moduleVersion: '1.2.0',
    moduleManifestJson: JSON.stringify(espManifest), schedule: espSchedule, parametersJson: '{"targetFrequencyHz":52.5,"mode":"Trim","allowIncrease":true}', mode: 'Shadow', status: 'Active',
    createdAtUtc: iso(3000), assetBindings: [{ role: 'well', assetId: id(11), parameterOverridesJson: '{}' }], dataBindings: [], view: null }] };
const executions = [
  exec(1, 'Shadow', 'Completed', 'RecommendationProduced', 3, id(11)),
  exec(2, 'Shadow', 'Completed', 'NoAction', 13, id(12)),
  exec(3, 'Shadow', 'Failed', null, 23, id(11)),
  exec(4, 'Shadow', 'Running', null, 1, id(12)),
];
const responses = {
  '/api/v1/security/me': { userId: id(900), identityName: 'FIELD\\10482267', displayName: 'Alex Rivera', isActive: true,
    permissions: ['assets.read', 'assets.manage', 'configured-logic.read', 'configured-logic.manage', 'executions.read',
      'executions.request', 'recommendations.read', 'recommendations.decide', 'logic.read', 'logic.manage', 'security.manage'],
    roleNames: ['Admin'] },
  '/api/v1/system/health': { status: 'Degraded', componentCount: 4, unhealthyCount: 1 },
  '/api/v1/system/info': { product: 'WellSite AutoPilot', components: [
    { name: 'Server', version: '0.1.0', status: 'Healthy' }, { name: 'Integration Gateway', version: '0.1.0', status: 'Healthy' },
    { name: '.NET Worker', version: '0.1.0', status: 'Healthy' }, { name: 'NATS JetStream', version: '2.11', status: 'Degraded' }] },
  '/api/v1/asset-types': [
    { id: typeWell, key: 'well', displayName: 'Well', schemaVersion: 1, attributeSchemaJson: '{}', isActive: true, createdAtUtc: iso(9500),
      hiddenAtUtc: null, hiddenBy: null, hiddenNote: null },
    { id: typePad, key: 'pad', displayName: 'Pad', schemaVersion: 1, attributeSchemaJson: '{}', isActive: true, createdAtUtc: iso(9500),
      hiddenAtUtc: null, hiddenBy: null, hiddenNote: null }],
  '/api/v1/assets': assets,
  '/api/v1/assets/capabilities': { canCreateRoot: true, canCreateUnderAuthorizedParents: true },
  '/api/v1/executions': executions,
  '/api/v1/logic-modules': [{ id: id(400), moduleId: 'esp-frequency-optimizer', version: '1.2.0', displayName: 'ESP frequency optimizer',
    publisher: 'Weatherford', runtime: 'DotNet', executionProfile: 'ScheduledOneShot', manifestJson: JSON.stringify(espManifest), packageSha256: 'ab'.repeat(32),
    trustStatus: 'TrustedPublisher', isEnabled: true, installedAtUtc: iso(5000) },
  { id: id(401), moduleId: 'esp-frequency-optimizer', version: '1.3.0', displayName: 'ESP frequency optimizer',
    publisher: 'Weatherford', runtime: 'DotNet', executionProfile: 'ScheduledOneShot', manifestJson: JSON.stringify(espManifest), packageSha256: 'cd'.repeat(32),
    trustStatus: 'Untrusted', isEnabled: false, installedAtUtc: iso(60) },
  { id: id(402), moduleId: 'esp-frequency-optimizer', version: '1.0.0', displayName: 'ESP frequency optimizer',
    publisher: 'Weatherford', runtime: 'DotNet', executionProfile: 'ScheduledOneShot', manifestJson: JSON.stringify(espManifest), packageSha256: 'ef'.repeat(32),
    trustStatus: 'CustomerApproved', isEnabled: false, installedAtUtc: iso(20000) }],
  '/api/v1/security/roles': [
    { roleId: id(800), key: 'administrator', name: 'Administrator', description: 'Full access, including security.', isSystem: true, isActive: true, revision: 1, createdAtUtc: iso(9000), updatedAtUtc: iso(9000), permissions: ['assets.read', 'assets.manage', 'security.manage'] },
    { roleId: id(801), key: 'field-operator', name: 'Field operator', description: 'Runs logic and reviews recommendations for assigned wells.', isSystem: false, isActive: true, revision: 3, createdAtUtc: iso(5000), updatedAtUtc: iso(300), permissions: ['assets.read', 'recommendations.read'] },
    { roleId: id(802), key: 'retired-viewer', name: 'Retired viewer', description: 'No longer assigned.', isSystem: false, isActive: false, revision: 1, createdAtUtc: iso(4000), updatedAtUtc: iso(2000), permissions: ['assets.read'] }],
  '/api/v1/security/role-permissions': [
    { key: 'assets.read', category: 'Assets', scopeKind: 'ResourceScoped', isPrivileged: false },
    { key: 'assets.manage', category: 'Assets', scopeKind: 'DeploymentWide', isPrivileged: false },
    { key: 'recommendations.read', category: 'Recommendations', scopeKind: 'ResourceScoped', isPrivileged: false },
    { key: 'security.manage', category: 'Security', scopeKind: 'DeploymentWide', isPrivileged: true }],
  '/api/v1/security/users': [
    { userId: id(900), identityName: 'FIELD\\10482267', displayName: 'Alex Rivera', isActive: true, createdAtUtc: iso(9000), lastSeenAtUtc: iso(1), activeDirectGrantCount: 2 },
    { userId: id(901), identityName: 'FIELD\\10551903', displayName: null, isActive: true, createdAtUtc: iso(30), lastSeenAtUtc: iso(5), activeDirectGrantCount: 0 },
    { userId: id(902), identityName: 'FIELD\\10337741', displayName: 'Morgan Lee', isActive: true, createdAtUtc: iso(5000), lastSeenAtUtc: iso(90), activeDirectGrantCount: 1 },
    { userId: id(903), identityName: 'FIELD\\10299120', displayName: 'Sam Patel', isActive: false, createdAtUtc: iso(6000), lastSeenAtUtc: iso(4000), activeDirectGrantCount: 0 }],
  '/api/v1/connections': [{ id: id(950), name: 'ForeSite', adapterKey: 'foresite', settingsVersion: 1,
    settings: { baseUrl: 'https://foresite.example.com' }, isEnabled: true, revision: 2, createdAtUtc: iso(9000), updatedAtUtc: iso(300),
    lastTest: { outcome: 'Healthy', message: 'Connected.', actingAs: 'FIELD\\10482267', testedAtUtc: iso(5), testedRevision: 2, source: 'scheduled' }, lastTestIsCurrent: true, hasImports: true }],
  '/api/v1/connections/adapters': [{ key: 'foresite', displayName: 'ForeSite', description: 'Weatherford ForeSite production data.',
    settingsVersion: 1, capabilities: ['Discover', 'Import'], canDiscover: true, groupingFields: [], commands: [],
    assetNoun: { singular: 'well', plural: 'wells' },
    fields: [{ key: 'baseUrl', label: 'Server address', helpText: 'The ForeSite server.', kind: 'Url', required: true, maxLength: 200, hasSuggestions: false }] }],
  // Providers by the names their adapters give themselves (GET /adapter-names), which every page shows in place of the key.
  '/api/v1/adapter-names': [{ adapterKey: 'foresite', displayName: 'ForeSite' }],
  // The adapter operation catalogue stays empty, so source pickers show no suggestions; nothing here reaches a provider.
  '/api/v1/connections/adapter-operations': [],
  '/api/v1/control/actions': [],
  '/api/v1/guided-module-submissions': [],
  '/api/v1/security/assets/directory': [],
  '/api/v1/asset-views': [],
  '/api/v1/assets/owners': [{ connectionId: null, connectionName: null, isEnabled: true, topLevelCount: 2, assetCount: 4 }],
  '/api/v1/configured-logic': [configuredDetail],
  ['/api/v1/configured-logic/' + id(500)]: configuredDetail,
  '/api/v1/control/kill-switch': { engaged: false, autonomousControlEnabled: false, changedBy: null, changedAtUtc: null, reason: null },
  '/api/v1/recommendations': [
    { id: id(700), assetId: id(11), status: 'Created', canDecide: true, command: 'Set pump speed', suggestedValue: 58, unit: 'Hz',
      moduleId: 'esp-frequency-optimizer', moduleVersion: '1.2.0', reasonCode: 'pump_efficiency_low', quantity: 'PumpSpeed',
      executionId: id(101), configuredLogicId: id(500), configurationRevisionId: id(300), createdAtUtc: iso(6),
      code: 'pump_efficiency_low', intentIndex: 0, controlActionId: null, decisionBy: null, decisionAtUtc: null, decisionReason: null, expiresAtUtc: new Date(now + 3_600_000).toISOString() },
    { id: id(701), assetId: id(12), status: 'Created', canDecide: false, command: 'Lower choke', suggestedValue: 12, unit: '%',
      moduleId: 'esp-frequency-optimizer', moduleVersion: '1.2.0', reasonCode: 'intake_pressure_high', quantity: 'ChokePosition',
      executionId: id(102), configuredLogicId: id(500), configurationRevisionId: id(300), createdAtUtc: iso(40),
      code: 'intake_pressure_high', intentIndex: 0, controlActionId: null, decisionBy: null, decisionAtUtc: null, decisionReason: null, expiresAtUtc: new Date(now + 3_000_000).toISOString() }],
};
// One authoring draft, started from a shipped sample and read straight from the server source, so the Workflow tab
// can be reviewed with real inputs, settings, audits, calculations, rules, state and tests. The adapter operation
// catalogue stays empty (the unknown-path default), so source pickers show no suggestions; nothing here reaches a provider.
const sampleDir = new URL('../../src/server/WellSiteAutoPilot.Application/Logic/Samples/unico-target-fillage/', import.meta.url);
const sampleFile = name => readFileSync(new URL(name, sampleDir), 'utf8');
const sampleInfo = JSON.parse(sampleFile('sample.json'));
const authoringDraft = { id: id(1200), revision: 3, manifestJson: sampleFile('module.manifest.json'), sourceHints: [],
  rulesJson: sampleFile('module.rules.json'), scenariosJson: sampleFile('scenarios.json'), updatedAtUtc: iso(45),
  submitted: false, latestReview: null, codeRuntime: null, codeFiles: null };
// The setpoints the sample reads, as the server lists them (GuidedSampleSetpoints.Of): the author confirms each on start.
const sampleSetpoints = JSON.parse(authoringDraft.manifestJson).dataRequirements
  .filter(input => input.requiredCapability === 'engineering.setpoint')
  .map(input => {
    const [, group, ordinal, elementId] = /^([^#:]+)(?:#(\d+))?:(.+)$/.exec(input.quantity);
    return { inputId: input.id, name: input.alias || input.quantity, group, ordinal: ordinal === undefined ? null : Number(ordinal),
      elementId, unit: input.canonicalUnit ?? '' };
  });
// A module just started: a name and a provider, saved with no inputs and no logic, as the page's own blank contract
// (blankContractManifest in src/web/src/views/contractManifest.ts) has it. This is where an author begins, so the Flow
// tab's first screen is reviewed against it.
const emptyDraft = { id: id(1201), revision: 1, sourceHints: [], rulesJson: null, scenariosJson: null,
  updatedAtUtc: iso(5), submitted: false, latestReview: null, codeRuntime: null, codeFiles: null,
  manifestJson: JSON.stringify({ requiredAdapterKey: sampleInfo.adapterKey, manifestVersion: 2,
    moduleId: 'authoring.00000000-0000-4000-8000-000000001201', version: '1.0.0', displayName: 'Reading unavailable',
    publisher: 'WellSite AutoPilot', runtime: 'DotNet', executionProfile: 'ScheduledOneShot', entryPoint: 'contract.unset',
    minimumSdkVersion: '1.2.0', assetRequirements: [{ role: 'asset', minimumCount: 1, maximumCount: 1, requiredTraits: [] }],
    dataRequirements: [], commandRequirements: [], outputRequirements: [] }) };
// An approved version, copied from the sample, with a name as long as authors give them: the header's read-only state,
// where the name is a heading, the status says Approved and the actions are Copy as new module and Create new version.
// It is opened by address only, so the drafts list and every other review stay as they were.
const approvedManifest = JSON.parse(authoringDraft.manifestJson);
const approvedDraft = { ...authoringDraft, id: id(1202),
  manifestJson: JSON.stringify({ ...approvedManifest, moduleId: 'authoring.00000000-0000-4000-8000-000000001202',
    displayName: 'Target fillage - speed window (VFD) copy' }),
  origin: { kind: 'Sample', sourceId: sampleInfo.id, sourceTitle: sampleInfo.title, sourceVersion: null },
  latestReview: { revision: 3, status: 'Approved', submittedAtUtc: iso(50), decidedAtUtc: iso(40), decisionBy: 'FIELD\\reviewer' } };
Object.assign(responses, {
  ['/api/v1/guided-module-drafts/' + approvedDraft.id]: approvedDraft,
  '/api/v1/guided-module-drafts': [emptyDraft, authoringDraft],
  ['/api/v1/guided-module-drafts/' + authoringDraft.id]: authoringDraft,
  ['/api/v1/guided-module-drafts/' + emptyDraft.id]: emptyDraft,
  '/api/v1/guided-module-drafts/providers': [{ adapterKey: sampleInfo.adapterKey, displayName: 'ForeSite', currentValuesOnly: false, externalSources: [] }],
  '/api/v1/guided-module-samples': [{ id: sampleInfo.id, title: sampleInfo.title, summary: sampleInfo.summary, adapterKey: sampleInfo.adapterKey,
    category: sampleInfo.category, tags: sampleInfo.tags, showcases: sampleInfo.showcases, limitations: sampleInfo.limitations,
    setpoints: sampleSetpoints }],
});
// Exercise multiple saved deployments and catalog versions in the Logic visual review.
if (process.env.LOGIC_CONFIGURATIONS_PREVIEW === '1') {
  const connectionA = responses['/api/v1/connections'][0];
  connectionA.name = 'ForeSite System A';
  const connectionB = { ...connectionA, id: id(951), name: 'ForeSite System B' };
  responses['/api/v1/connections'].push(connectionB);
  responses['/api/v1/security/me'].permissions.push('connections.read');
  responses['/api/v1/logic-modules'][1].isEnabled = true;
  responses['/api/v1/logic-modules'][1].trustStatus = 'CustomerApproved';
  const view = (n, connectionId, name) => ({
    id: id(n), connectionId, name, revision: 1, memberCount: 1, hasUnavailableMembers: false,
    createdAtUtc: iso(4000), updatedAtUtc: iso(4000), canEdit: false, canDelete: false,
  });
  const viewA = view(960, connectionA.id, 'West wells');
  const viewB = view(961, connectionB.id, 'East wells');
  responses['/api/v1/asset-views'] = [viewA, viewB];
  const viewRef = ({ id: viewId, connectionId, revision }) => ({ viewId, connectionId, revision, role: 'well' });
  configuredDetail.revisions[0].view = viewRef(viewA);
  const second = {
    ...configuredDetail, id: id(501), name: 'ESP frequency — East field', activeRevisionId: id(301),
    revisions: [{
      ...configuredDetail.revisions[0], id: id(301), moduleVersion: '1.3.0', view: viewRef(viewB),
      assetBindings: [{ role: 'well', assetId: id(12), parameterOverridesJson: '{}' }],
    }],
  };
  responses['/api/v1/configured-logic'].push(second);
  responses['/api/v1/configured-logic/' + second.id] = second;
  // One configuration that recommends and declares a command, so the autonomy policy section shows in the preview
  // (it is left out for Shadow and for modules that send nothing). The policy bounds that command and lets approved
  // recommendations through; the kill switch is off, as on a healthy site.
  const commandManifest = { ...espManifest, version: '1.4.0', commandRequirements: [
    { id: 'set-frequency', assetRole: 'well', command: 'SetVsdFrequency', quantity: 'VsdFrequency', canonicalUnit: 'Hz' }] };
  // The section reads whether the installed module declares a command, so the version that does is installed too.
  responses['/api/v1/logic-modules'].push({ ...responses['/api/v1/logic-modules'][1], id: id(402), version: '1.4.0',
    manifestJson: JSON.stringify(commandManifest), packageSha256: 'ef'.repeat(32), installedAtUtc: iso(600) });
  const third = {
    ...configuredDetail, id: id(502), name: 'ESP frequency — North field', activeRevisionId: id(302),
    revisions: [{
      ...configuredDetail.revisions[0], id: id(302), mode: 'Recommendation', moduleVersion: '1.4.0',
      moduleManifestJson: JSON.stringify(commandManifest), view: viewRef(viewA),
      assetBindings: [{ role: 'well', assetId: id(11), parameterOverridesJson: '{}' }],
    }],
  };
  responses['/api/v1/configured-logic'].push(third);
  responses['/api/v1/configured-logic/' + third.id] = third;
  responses['/api/v1/control/policies/' + third.id] = { configuredLogicId: third.id, enabled: true,
    allowApprovedRecommendations: true, maxActionsPerWindow: 4, windowSeconds: 3600,
    limits: [{ command: 'SetVsdFrequency', unit: 'Hz', minimumValue: 35, maximumValue: 60 }],
    updatedBy: 'Field operations', updatedAtUtc: iso(240), sinkKind: null };
  responses['/api/v1/control/kill-switch'] = { engaged: false, autonomousControlEnabled: true, changedBy: null,
    changedAtUtc: null, reason: null };
}
// A realistic estate for judging the Overview (OVERVIEW_ESTATE_PREVIEW=1): about 2,000 assets across three
// connections, ten wells with active logic in four configurations, a stream of repeated proposals on one well, and
// a run of repeated failures on another. This is what makes a flat list look wrong, so it is what to design against.
if (process.env.OVERVIEW_ESTATE_PREVIEW === '1') {
  const connectionBase = responses['/api/v1/connections'][0];
  const names = ['ForeSite - USDCFSEAPPTS004', 'CygNet - UDC1', 'Local test'];
  const outcomes = [['Healthy', 4], ['Healthy', 7], ['Unreachable', 22]];
  const conns = names.map((name, index) => ({ ...connectionBase, id: id(950 + index), name,
    lastTest: { ...connectionBase.lastTest, outcome: outcomes[index][0], testedAtUtc: iso(outcomes[index][1]) } }));
  responses['/api/v1/connections'] = conns;
  responses['/api/v1/security/me'].permissions.push('connections.read');
  const totals = [1204, 846, 38];
  responses['/api/v1/assets/owners'] = conns.map((connection, index) => ({
    connectionId: connection.id, connectionName: connection.name, isEnabled: true, topLevelCount: 40, assetCount: totals[index] }));
  const prefixes = ['RPOC_STANDARD_PU_Lufkin', 'AEPOC_ROTAFLEX_PU_WFT', 'ESP_PERMIAN_PU_Pad'];
  const estate = Array.from({ length: 100 }, (_, index) => ({
    id: id(2000 + index), assetTypeId: typeWell, name: `${prefixes[index % 3]}-${String(index + 1).padStart(5, '0')}`,
    parentAssetId: null, attributeValuesJson: '{}', isActive: true, createdAtUtc: iso(9000), ownerConnectionId: conns[index % 3].id }));
  responses['/api/v1/assets'] = estate;
  assets.splice(0, assets.length, ...estate);
  const moduleIds = ['pump-fillage-band-check', 'spm-band-check', 'daily-quantity-check', 'esp-frequency-optimizer',
    'gas-lift-optimizer', 'well-test-validator', 'alarm-watch'];
  responses['/api/v1/logic-modules'] = moduleIds.map((moduleId, index) => ({ id: id(400 + index), moduleId, version: '1.0.1',
    displayName: moduleId.split('-').map(word => word[0].toUpperCase() + word.slice(1)).join(' '), publisher: 'Weatherford',
    runtime: 'DotNet', executionProfile: 'ScheduledOneShot', manifestJson: JSON.stringify({ ...espManifest, moduleId, version: '1.0.1' }), packageSha256: 'ab'.repeat(32),
    trustStatus: 'CustomerApproved', isEnabled: true, installedAtUtc: iso(5000) }));
  const plan = [
    ['Pump Fillage band check', 'pump-fillage-band-check', 'Recommendation', [0, 3]],
    ['SPM band check', 'spm-band-check', 'Shadow', [1, 4, 7]],
    ['Daily quantity check', 'daily-quantity-check', 'Recommendation', [2, 5]],
    ['Alarm watch', 'alarm-watch', 'Shadow', [6, 8, 9]]];
  const configs = plan.map(([name, moduleId, mode, wells], index) => ({ ...configuredDetail, id: id(500 + index), name,
    activeRevisionId: id(300 + index), revisions: [{ ...configuredDetail.revisions[0], id: id(300 + index),
      moduleId, moduleVersion: '1.0.1', mode, assetBindings: wells.map(well => ({ role: 'well', assetId: estate[well].id, parameterOverridesJson: '{}' })) }] }));
  responses['/api/v1/configured-logic'] = configs;
  configs.forEach(config => { responses['/api/v1/configured-logic/' + config.id] = config; });
  executions.splice(0, executions.length);
  const failedRun = index => ({ ...exec(index, 'Recommendation', 'Failed', null, index * 1.1, estate[0].id),
    executionId: id(3000 + index), logicInstanceId: id(500), configurationRevisionId: id(300), moduleId: 'pump-fillage-band-check' });
  for (let index = 0; index < 26; index++) executions.push(failedRun(index));
  for (let index = 26; index < 50; index++) {
    const config = index % 4, well = plan[config][3][index % plan[config][3].length];
    executions.push({ ...exec(index, plan[config][2], 'Completed', 'NoAction', index * 1.1, estate[well].id),
      executionId: id(3000 + index), logicInstanceId: id(500 + config), configurationRevisionId: id(300 + config), moduleId: plan[config][1] });
  }
  const proposals = Array.from({ length: 50 }, (_, index) => ({ id: id(4000 + index), assetId: estate[index % 6].id, status: 'Created', canDecide: true,
    command: 'Advisory review: Vfdmax spm', suggestedValue: 10 + (index % 7) * 0.7, unit: null, moduleId: 'pump-fillage-band-check',
    moduleVersion: '1.0.1', reasonCode: 'band_check', quantity: 'VfdmaxSpm', executionId: id(3000 + index), configuredLogicId: id(500),
    configurationRevisionId: id(300), createdAtUtc: iso(4 + index * 14), expiresAtUtc: new Date(now + 3_600_000).toISOString(),
    code: 'band_check', intentIndex: 0, controlActionId: null, decisionBy: null, decisionAtUtc: null, decisionReason: null }));
  responses['/api/v1/recommendations'] = proposals;
}
// Optional live-update hub (MOCK_HUB=1): just enough of SignalR's long-polling transport for the
// browser client to connect. Without it /hubs/changes is a 404 and the page falls back to polling,
// which is also worth previewing. POST /__mock/change?area=assets pushes a change signal.
const hubEnabled = process.env.MOCK_HUB === '1';
const RS = '\u001e';
const hubConnections = new Map();
const hubSend = (connection, text) => {
  if (connection.waiting) { const waiting = connection.waiting; connection.waiting = null; waiting.writeHead(200); waiting.end(text); }
  else connection.queue.push(text);
};
function handleHub(req, res, url) {
  const send = (status, body, type = 'application/json') => { res.writeHead(status, { 'content-type': type }); res.end(body); };
  if (url.pathname === '/hubs/changes/negotiate' && req.method === 'POST') {
    const token = 'mock-' + Math.random().toString(36).slice(2);
    hubConnections.set(token, { queue: [], waiting: null, started: false });
    send(200, JSON.stringify({ negotiateVersion: 1, connectionId: token + '-id', connectionToken: token,
      availableTransports: [{ transport: 'LongPolling', transferFormats: ['Text', 'Binary'] }] }));
    return;
  }
  const connection = hubConnections.get(url.searchParams.get('id') ?? '');
  if (url.pathname !== '/hubs/changes' || !connection) { send(404, '{}'); return; }
  if (req.method === 'GET') {
    if (!connection.started) { connection.started = true; res.writeHead(200); res.end(); return; }
    if (connection.queue.length) { res.writeHead(200); res.end(connection.queue.splice(0).join('')); return; }
    connection.waiting = res; setTimeout(() => { if (connection.waiting === res) { connection.waiting = null; res.writeHead(200); res.end(); } }, 30_000);
    return;
  }
  if (req.method === 'DELETE') { hubConnections.delete(url.searchParams.get('id')); send(202, ''); return; }
  let body = ''; req.on('data', chunk => { body += chunk; });
  req.on('end', () => {
    if (body.includes('"protocol"')) hubSend(connection, '{}' + RS);
    send(200, '');
  });
}
const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff2': 'font/woff2' };
// Every JSON answer is checked against the Server's API description when the checkout has one (build the Server to
// write it). GET /__mock/contract lists what differs and which endpoints the pages asked for that the mock only
// answered with its catch-all empty list; the browser reviews fail on either, so the preview cannot drift unseen.
const spec = loadSpec(process.env.MOCK_OPENAPI ? new URL(`file://${path.resolve(process.env.MOCK_OPENAPI)}`) : undefined);
const contractProblems = new Set();
const unmocked = new Set();
function watchContract(req, res, url) {
  if (!spec || req.method !== 'GET' || !url.pathname.startsWith('/api/')) return;
  const end = res.end.bind(res);
  res.end = (chunk, ...rest) => {
    let body;
    try { body = res.statusCode === 200 && chunk ? JSON.parse(String(chunk)) : undefined; } catch { body = undefined; }
    if (body !== undefined) {
      for (const line of checkResponse(spec, req.method, url.pathname, res.statusCode, body)) contractProblems.add(line);
    }
    return end(chunk, ...rest);
  };
}

http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  if (url.pathname === '/__mock/contract' && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ checked: Boolean(spec), problems: [...contractProblems].sort(), unmocked: [...unmocked].sort() })); return;
  }
  if (url.pathname === '/__mock/routes' && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify(Object.keys(responses).filter(key => key.startsWith('/api/')))); return;
  }
  watchContract(req, res, url);
  if (hubEnabled && url.pathname === '/__mock/change' && req.method === 'POST') {
    const area = url.searchParams.get('area') ?? 'assets';
    for (const connection of hubConnections.values()) {
      hubSend(connection, JSON.stringify({ type: 1, target: 'changed', arguments: [area] }) + RS);
    }
    res.writeHead(204); res.end(); return;
  }
  if (hubEnabled && url.pathname.startsWith('/hubs/changes')) { handleHub(req, res, url); return; }
  const change = url.pathname.match(/^\/api\/v1\/logic-modules\/[^/]+\/([^/]+)\/(approve|retire)$/);
  if (change && req.method === 'POST') {
    const module = responses['/api/v1/logic-modules'].find(item => item.version === decodeURIComponent(change[1]));
    if (change[2] === 'approve') Object.assign(module, { trustStatus: 'CustomerApproved', isEnabled: true });
    else module.isEnabled = false;
    res.writeHead(200, { 'content-type': 'application/json' }); res.end(JSON.stringify(module)); return;
  }
  if (url.pathname === '/api/v1/security/audit-events') {
    // Recent events, newest first; the cursor is just the next offset. The first ones mirror a real session:
    // a connection flapping, then one person creating, validating and activating logic and approving a module.
    const person = { actorUserId: id(900), actorIdentity: 'FIELD\\10482267', actorName: 'Sri Mallepudi' };
    const monitor = { actorUserId: null, actorIdentity: 'system:connection-monitor', actorName: null };
    const publisher = { actorUserId: null, actorIdentity: 'system:package-publisher', actorName: null };
    const connection = { targetType: 'connection', targetId: id(501), targetName: 'ForeSite', assetId: null, correlationId: null };
    const logic = { targetType: 'ConfiguredLogic', targetId: id(502), targetName: 'Gas lift optimizer', assetId: null, correlationId: 'c0ffee-4f2a' };
    const module = { targetType: 'logic-module', targetId: id(503), targetName: 'ForeSite well test v1.2.0', assetId: null, correlationId: null };
    const flip = (from, to) => JSON.stringify({ AdapterKey: 'foresite', From: from, To: to });
    const recent = [
      { ...monitor, ...connection, minutes: 2, action: 'connection.status_changed', detailsJson: flip('Unreachable', 'Healthy') },
      { ...monitor, ...connection, minutes: 63, action: 'connection.status_changed', detailsJson: flip('Healthy', 'Unreachable') },
      { ...monitor, ...connection, minutes: 175, action: 'connection.status_changed', detailsJson: flip('Unreachable', 'Healthy') },
      { ...monitor, ...connection, minutes: 186, action: 'connection.status_changed', detailsJson: flip('Healthy', 'Unreachable') },
      { ...person, ...logic, minutes: 1250, action: 'CONFIGURED_LOGIC_REVISION_ACTIVATED', detailsJson: JSON.stringify({ RevisionNumber: 1 }) },
      { ...person, ...logic, minutes: 1250, action: 'CONFIGURED_LOGIC_REVISION_VALIDATED', detailsJson: JSON.stringify({ RevisionNumber: 1 }) },
      { ...person, ...logic, minutes: 1250, action: 'CONFIGURED_LOGIC_CREATED', detailsJson: JSON.stringify({ RevisionNumber: 1 }) },
      { ...publisher, ...module, minutes: 1251, action: 'logic-module.package-published', detailsJson: '{}' },
      { ...person, ...module, minutes: 1251, action: 'logic-module.approved', detailsJson: JSON.stringify({ reason: 'Reviewed against the vendor release notes.' }) },
    ].map((item, index) => ({ id: id(6000 + index), occurredAtUtc: iso(item.minutes), ...item }));
    recent.forEach(item => { delete item.minutes; });
    const kinds = [
      ['security.grant.created', 'security-access-grant', { scopeKind: 'ExactAssets', assetCount: 3 }],
      ['asset.created', 'asset', {}],
      ['recommendation.approved', 'recommendation', { note: 'Within operating limits.' }],
      ['security.role.updated', 'security-role', { revision: 4 }],
      ['future.unlabelled-action', 'Unknown', { nested: { ignored: true } }]];
    const older = Array.from({ length: 120 }, (_, index) => {
      const [action, targetType, details] = kinds[index % kinds.length];
      const named = targetType === 'asset' ? 'Well 14-22' : targetType === 'security-role' ? 'Field engineer' : null;
      return { id: id(7000 + index), occurredAtUtc: iso(2000 + index * 37), actorUserId: id(900),
        actorIdentity: index % 4 === 3 ? 'FIELD\\10337741' : 'FIELD\\10482267',
        actorName: index % 4 === 3 ? null : 'Sri Mallepudi', action, targetType,
        targetId: id(8000 + index), targetName: named, assetId: null, correlationId: null, detailsJson: JSON.stringify(details) };
    });
    const all = [...recent, ...older];
    const prefix = url.searchParams.get('actionPrefix') ?? '';
    const type = url.searchParams.get('targetType') ?? '';
    const limit = Math.min(Number(url.searchParams.get('limit') ?? 50), 50);
    const offset = url.searchParams.get('cursor') ? Number(Buffer.from(url.searchParams.get('cursor'), 'base64url').toString()) : 0;
    const matches = all.filter(item => item.action.startsWith(prefix) && (!type || item.targetType === type));
    const items = matches.slice(offset, offset + limit);
    const next = offset + limit < matches.length ? Buffer.from(String(offset + limit)).toString('base64url') : null;
    res.writeHead(200, { 'content-type': 'application/json' }); res.end(JSON.stringify({ items, nextCursor: next })); return;
  }
  const persona = personaOf(req);
  const granted = personaPermissions(persona);
  if (url.pathname === '/api/v1/security/me' && granted) {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ ...responses['/api/v1/security/me'], displayName: persona + ' (preview)', permissions: granted })); return;
  }
  if (granted && url.pathname.startsWith('/api/') && req.method === 'GET') {
    const rule = needs.find(([pattern]) => pattern.test(url.pathname));
    if (rule && !granted.includes(rule[1])) { res.writeHead(403, { 'content-type': 'application/json' }); res.end('{}'); return; }
  }
  if (url.pathname === '/api/v1/assets/capabilities') {
    const can = !granted || granted.includes('assets.manage');
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ canCreateRoot: can, canCreateUnderAuthorizedParents: can })); return;
  }
  if (url.pathname === '/api/v1/security/scheduler-read-authority' && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ mode: 'Gateway', source: 'Unset', servicePrincipalUserId: null, servicePrincipalIdentityName: null,
      servicePrincipalIsActive: false, updatedAtUtc: null, updatedByUserId: null })); return;
  }
  if (url.pathname === '/api/v1/recommendations/counts' && req.method === 'GET') {
    const items = responses['/api/v1/recommendations'];
    const waiting = items.filter(item => ['Created', 'Pending'].includes(item.status)).length;
    // The estate preview pretends more are waiting than the 50 the inbox loads, so exact totals are visible.
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ awaiting: waiting + (process.env.OVERVIEW_ESTATE_PREVIEW ? 87 : 0), expired: 0,
      decided: items.filter(item => ['Approved', 'Rejected', 'Executed'].includes(item.status)).length })); return;
  }
  if (url.pathname.startsWith('/api/v1/recommendations') && req.method === 'GET') {
    const decide = !granted || granted.includes('recommendations.decide');
    const items = responses['/api/v1/recommendations'].map(item => ({ ...item, canDecide: item.canDecide && decide }));
    const detail = url.pathname.match(/^\/api\/v1\/recommendations\/([^/]+)$/);
    const body = detail ? items.find(item => item.id === detail[1])
      : items.filter(item => (!url.searchParams.has('executionId') || item.executionId === url.searchParams.get('executionId')) &&
        (!url.searchParams.has('assetId') || item.assetId === url.searchParams.get('assetId')));
    res.writeHead(body ? 200 : 404, { 'content-type': 'application/json' });
    res.end(JSON.stringify(body ?? {})); return;
  }
  if (url.pathname === '/api/v1/security/users/page' && req.method === 'GET') {
    let items = responses['/api/v1/security/users'];
    const search = (url.searchParams.get('search') ?? '').toLowerCase();
    if (search) items = items.filter(item => [item.displayName, item.identityName].some(value => value?.toLowerCase().includes(search)));
    const status = url.searchParams.get('accountStatus');
    if (status === 'active' || status === 'inactive') items = items.filter(item => item.isActive === (status === 'active'));
    const assignments = url.searchParams.get('directAssignments');
    if (assignments === 'with' || assignments === 'without') items = items.filter(item => (item.activeDirectGrantCount > 0) === (assignments === 'with'));
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ items, nextCursor: null })); return;
  }
  const configResource = /^\/api\/v1\/configured-logic\/([^/]+)\/(schedule|activity)$/.exec(url.pathname);
  const config = configResource && responses['/api/v1/configured-logic/' + configResource[1]];
  if (config && configResource[2] === 'schedule' && req.method === 'GET') {
    const schedule = config.revisions.find(revision => revision.id === config.activeRevisionId)?.schedule;
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ configuredLogicId: config.id, activeRevisionId: config.activeRevisionId, version: 'preview-1', declared: schedule, effective: schedule,
      differsFromRevision: false, nextRunAtUtc: config.nextRunAtUtc, minimumCadenceSeconds: 60, maximumCadenceSeconds: 31536000,
      belowMinimum: false, canManage: !granted || granted.includes('configured-logic.manage'), changes: [], lastBlocked: null })); return;
  }
  if (config && configResource[2] === 'activity' && req.method === 'GET') {
    const runs = executions.filter(item => item.logicInstanceId === config.id).sort((a, b) => b.requestedAtUtc.localeCompare(a.requestedAtUtc));
    // How each bound asset's latest run stands, as the Server sums it for the active revision.
    const members = config.revisions.find(revision => revision.id === config.activeRevisionId)?.assetBindings.map(binding => binding.assetId) ?? [];
    const latest = members.map(assetId => runs.find(run => run.assetId === assetId)).filter(Boolean);
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ activeRevisionId: config.activeRevisionId, observedAtUtc: new Date(now).toISOString(), nextScheduledAtUtc: config.nextRunAtUtc,
      recentRuns: runs.slice(0, 2),
      fanOut: { memberCount: members.length, healthyCount: latest.filter(run => run.status === 'Completed').length,
        failedCount: latest.filter(run => run.status === 'Failed').length,
        pendingCount: members.length - latest.filter(run => ['Completed', 'Failed'].includes(run.status)).length,
        addedSinceLastRunAssetIds: [], removedSinceLastRunAssetIds: [],
        assets: latest.map(run => ({ assetId: run.assetId, executionId: run.executionId, status: run.status, requestedAtUtc: run.requestedAtUtc })) } })); return;
  }
  // Whether a module version's package is stored and ready to run, as the catalogue's readiness check reads it.
  if (/^\/api\/v1\/logic-modules\/[^/]+\/[^/]+\/package-state$/.test(url.pathname) && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ isStored: true, publicationRecorded: true, objectAvailable: true, publicationPending: false, attemptCount: 1,
      lastFailureCode: null, nextAttemptAtUtc: null, runtimeCompatible: true, workerHealthy: true, gatewayHealthy: true,
      preflightReady: true, compatibilityFailureCode: null, observedAtUtc: new Date(now).toISOString() })); return;
  }
  // A configuration with no autonomy policy yet: the Server answers 204, its normal state (no command permitted).
  if (/^\/api\/v1\/control\/policies\/[^/]+$/.test(url.pathname) && req.method === 'GET' && !(url.pathname in responses)) {
    res.writeHead(204); res.end(); return;
  }
  // A person's direct assignments; the preview has none to list.
  if (/^\/api\/v1\/security\/users\/[^/]+\/grants$/.test(url.pathname) && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' }); res.end('[]'); return;
  }
  if (granted && url.pathname.startsWith('/api/v1/configured-logic') && req.method === 'GET') {
    const manage = granted.includes('configured-logic.manage'), request = granted.includes('executions.request');
    const shape = item => ({ ...item, canManage: manage, canRequestShadow: request });
    const body = responses[url.pathname] ?? [];
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify(Array.isArray(body) ? body.map(shape) : shape(body))); return;
  }
  // The authoring page asks for the installed versions of its own module; answering with every module would mark a draft
  // whose version another module happens to share as approved, and lock it.
  if (url.pathname === '/api/v1/logic-modules' && url.searchParams.has('moduleId') && req.method === 'GET') {
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify(responses['/api/v1/logic-modules'].filter(item => item.moduleId === url.searchParams.get('moduleId'))));
    return;
  }
  if (url.pathname === '/api/v1/executions' && req.method === 'GET') {
    const items = executions.filter(item => (!url.searchParams.has('assetId') || item.assetId === url.searchParams.get('assetId')) &&
      (!url.searchParams.has('configuredLogicId') || item.logicInstanceId === url.searchParams.get('configuredLogicId')));
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify(items.slice(0, Number(url.searchParams.get('limit') ?? 100)))); return;
  }
  if (/^\/api\/v1\/assets\/[^/]+\/logic$/.test(url.pathname) && req.method === 'GET') {
    const assetId = url.pathname.split('/')[4];
    const items = configuredDetail.revisions.some(revision => revision.assetBindings.some(binding => binding.assetId === assetId))
      ? [{ configuration: configuredDetail, nextScheduledAtUtc: configuredDetail.nextRunAtUtc }] : [];
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ isGroupingNode: assetId === id(10), items, hasMore: false })); return;
  }
  // A run history: newest first for one configuration, optionally on one asset, so the inspector beside it can open.
  if (url.pathname === '/api/v1/executions/history' && req.method === 'GET') {
    const items = executions.filter(item => (!url.searchParams.has('assetId') || item.assetId === url.searchParams.get('assetId')) &&
      item.logicInstanceId === url.searchParams.get('configuredLogicId'))
      .sort((a, b) => b.requestedAtUtc.localeCompare(a.requestedAtUtc));
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ items: items.slice(0, Number(url.searchParams.get('limit') ?? 25)), nextCursor: null })); return;
  }
  const one = url.pathname.match(/^\/api\/v1\/(executions|assets)\/([^/]+)$/);
  if (one && one[2] !== 'owners' && req.method === 'GET') {
    const list = one[1] === 'executions' ? executions : assets;
    const item = list.find(entry => (entry.executionId ?? entry.id) === decodeURIComponent(one[2]));
    res.writeHead(item ? 200 : 404, { 'content-type': 'application/json' }); res.end(JSON.stringify(item ?? {})); return;
  }
  if (/^\/api\/v1\/assets\/[^/]+\/source$/.test(url.pathname)) { res.writeHead(404); res.end(); return; }
  if (url.pathname.startsWith('/api/')) {
    if (req.method === 'GET' && !(url.pathname in responses)) unmocked.add(url.pathname.replace(/\/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi, '/{id}'));
    const body = responses[url.pathname] ?? [];
    res.writeHead(200, { 'content-type': 'application/json' }); res.end(JSON.stringify(body)); return;
  }
  const file = path.join(dist, url.pathname === '/' ? 'index.html' : url.pathname);
  try { const data = await readFile(file); res.writeHead(200, { 'content-type': types[path.extname(file)] ?? 'application/octet-stream' }); res.end(data); }
  catch { res.writeHead(404); res.end(); }
}).listen(port, '127.0.0.1', function ready() { console.log('mock ready', this.address().port); });
