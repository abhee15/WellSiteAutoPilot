import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { ModuleAuthoringWorkspace, ModuleReview } from '../../src/views/GuidedAuthoringPage';
import { GuidedLivePreview } from '../../src/views/GuidedLivePreview';
import { GuidedQuantityDiscovery } from '../../src/views/GuidedQuantityDiscovery';
import { EditorView } from '@codemirror/view';
import { addRule, emptyRules, serializeRules, updateRule } from '../../src/views/rulesModel';
import {
  approveGuidedModuleSubmission,
  checkGuidedModuleAssetCompatibility,
  copyGuidedModuleDraftAsNewModule,
  createGuidedModuleDraft,
  createGuidedModuleDraftVersion,
  discoverGuidedModuleQuantities,
  editGuidedModuleDraft,
  getGuidedModuleDraft,
  getGuidedModuleSubmission,
  listGuidedModuleDrafts,
  listGuidedModuleProviders,
  listGuidedModuleQuantitySources,
  listGuidedModuleSamples,
  listLogicModules,
  listPendingGuidedModuleSubmissions,
  previewGuidedModuleInputHistory,
  previewGuidedModuleProductionDays,
  previewGuidedModuleRulesWithLiveInputs,
  previewGuidedModuleSurfaceCards,
  requestGuidedModuleSubmissionChanges,
  submitGuidedModuleRules,
  withdrawGuidedModuleSubmission,
} from '../../src/api/generated/v1/sdk.gen';

afterEach(cleanup);

vi.mock('../../src/api/generated/v1/sdk.gen', () => ({
  approveGuidedModuleSubmission: vi.fn(),
  checkGuidedModuleAssetCompatibility: vi.fn(),
  copyGuidedModuleDraftAsNewModule: vi.fn(),
  createGuidedModuleDraft: vi.fn(),
  createGuidedModuleDraftVersion: vi.fn(),
  discoverGuidedModuleQuantities: vi.fn(),
  editGuidedModuleDraft: vi.fn(),
  getGuidedModuleDraft: vi.fn(),
  getGuidedModuleSubmission: vi.fn(),
  listConnectionAdapters: vi.fn().mockResolvedValue({ data: [] }),
  listGuidedModuleDrafts: vi.fn(),
  listGuidedModuleProviders: vi.fn(),
  listGuidedModuleQuantitySources: vi.fn().mockResolvedValue({
    data: { sources: ['CurrentValues', 'DailyAverages', 'WellTrend', 'WellTest', 'Points'] },
  }),
  listGuidedModuleSamples: vi.fn().mockResolvedValue({ data: [] }),
  listLogicModules: vi.fn(),
  listPendingGuidedModuleSubmissions: vi.fn(),
  previewGuidedModuleInputHistory: vi.fn(),
  previewGuidedModuleProductionDays: vi.fn(),
  previewGuidedModuleRulesWithLiveInputs: vi.fn(),
  previewGuidedModuleSurfaceCards: vi.fn(),
  requestGuidedModuleSubmissionChanges: vi.fn(),
  submitGuidedModuleRules: vi.fn(),
  withdrawGuidedModuleSubmission: vi.fn(),
}));

async function atHash(hash: string, check: () => Promise<void> | void) {
  window.history.replaceState(null, '', hash);
  try {
    await check();
  } finally {
    window.history.replaceState(null, '', window.location.pathname);
  }
}

it('offers only the quantity sources the connection serves', async () => {
  vi.mocked(listGuidedModuleQuantitySources).mockResolvedValueOnce({
    data: { sources: ['WellTrend', 'Points'] },
  } as never);
  render(
    <GuidedQuantityDiscovery
      draftId="d"
      revision={1}
      assetId="a"
      inputs={[]}
      busy={false}
      onHistory={() => {}}
      onDaily={() => {}}
      onChange={() => {}}
    />,
  );
  await screen.findByRole('option', { name: 'Point catalog' });
  expect(screen.getByRole('option', { name: 'Well trend' })).toBeTruthy();
  expect(screen.queryByRole('option', { name: 'Daily averages' })).toBeNull();
  expect(screen.queryByRole('option', { name: 'Well test' })).toBeNull();
});

it('shows an author only the modules list and a link to the new flow, never the legacy editor', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listPendingGuidedModuleSubmissions).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      {
        id: 'd1',
        revision: 1,
        manifestJson: JSON.stringify({ displayName: 'Existing draft', requiredAdapterKey: 'foresite' }),
        rulesJson: '{}',
        updatedAtUtc: '2026-11-26T12:00:00Z',
      },
    ],
  } as never);
  await atHash('#authoring', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByRole('link', { name: 'Existing draft' })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Modules' }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('link', { name: 'Starter kits' }).getAttribute('href')).toBe('#authoring/starter-kits');
    expect(
      screen
        .queryByRole('navigation', { name: 'Module authoring sections' })
        ?.querySelector('a[href="#authoring/reviews"]'),
    ).toBeNull();
    expect(screen.queryByRole('region', { name: 'Start from a sample' })).toBeNull();
    expect(screen.getByRole('link', { name: 'New module' }).getAttribute('href')).toBe('#authoring/new');
    expect(screen.getByRole('tab', { name: 'In progress (1)' })).toBeTruthy();
    expect(screen.queryByLabelText('Open draft')).toBeNull();
    expect(screen.queryByLabelText('Show drafts for provider')).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Module details' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Untitled module' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save draft' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Submit for review' })).toBeNull();
  });
});

it('gives starter kits their own addressable tab without loading the modules list', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [{ adapterKey: 'foresite', displayName: 'ForeSite' }],
  } as never);
  vi.mocked(listGuidedModuleSamples).mockResolvedValue({
    data: [
      {
        id: 'target-fillage',
        title: 'Target fillage',
        summary: 'Keeps fillage near target.',
        adapterKey: 'foresite',
        showcases: ['Ordered rules'],
        limitations: ['Advisory only'],
      },
    ],
  } as never);
  vi.mocked(listGuidedModuleDrafts).mockClear();
  await atHash('#authoring/starter-kits', async () => {
    render(
      <ModuleAuthoringWorkspace
        permissions={['logic.authoring.manage', 'logic.authoring.review']}
        onRefresh={async () => {}}
      />,
    );
    expect(await screen.findByRole('heading', { name: 'Target fillage' })).toBeTruthy();
    expect(screen.getByText('ForeSite')).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Starter kits' }).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('link', { name: 'Reviews' }).getAttribute('href')).toBe('#authoring/reviews');
    expect(
      [...screen.getByRole('navigation', { name: 'Module authoring sections' }).querySelectorAll('a')].map((link) =>
        link.textContent?.trim(),
      ),
    ).toEqual(['Modules', 'Reviews', 'Starter kits']);
    expect(listGuidedModuleDrafts).not.toHaveBeenCalled();
  });
});

it('warns when a new module reuses a name the author already has, without blocking it', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [{ id: 'd1', revision: 1, manifestJson: JSON.stringify({ displayName: 'Plunger Lift' }) }],
  } as never);
  await atHash('#authoring/new', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const name = await screen.findByLabelText('Name');
    fireEvent.change(name, { target: { value: 'Well Check' } });
    expect(screen.queryByText(/already have a module called/)).toBeNull();
    fireEvent.change(name, { target: { value: ' plunger lift ' } });
    expect(await screen.findByText(/already have a module called plunger lift/)).toBeTruthy();
  });
});

it('locks the authoring editor while the current revision is in review', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'locked-draft',
      revision: 3,
      manifestJson: JSON.stringify({ moduleId: 'locked', version: '1.0.0', displayName: 'Locked review' }),
      rulesJson: serializeRules(emptyRules),
      latestReview: { revision: 3, status: 'InReview', submittedAtUtc: '2026-12-15T18:00:00Z' },
    },
  } as never);
  await atHash('#authoring/draft:locked-draft', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    // A name that cannot change is the header's heading, not a greyed-out field.
    expect(await screen.findByRole('heading', { level: 2, name: 'Locked review' })).toBeTruthy();
    expect(screen.queryByLabelText('Module name')).toBeNull();
    expect(screen.getByText('In review')).toBeTruthy();
    expect(screen.getByText(/Submitted as revision 3/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });
});

it('restores editing and shows the reviewer feedback after changes are requested', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'returned-draft',
      revision: 3,
      manifestJson: JSON.stringify({ moduleId: 'returned', version: '1.0.0', displayName: 'Returned review' }),
      rulesJson: serializeRules(emptyRules),
      latestReview: {
        revision: 3,
        status: 'ChangesRequested',
        submittedAtUtc: '2026-12-15T18:00:00Z',
        decidedAtUtc: '2026-12-15T18:05:00Z',
        decisionBy: 'FIELD\\reviewer',
        reason: 'Add the missing boundary case.',
      },
    },
  } as never);
  await atHash('#authoring/draft:returned-draft', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const name = await screen.findByLabelText('Module name');
    expect((name as HTMLInputElement).disabled).toBe(false);
    expect(screen.getByText(/Changes were requested for revision 3: Add the missing boundary case/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
  });
});

function reviewDraft(id: string, latestReview: Record<string, unknown>) {
  return {
    id,
    revision: 3,
    manifestJson: JSON.stringify({ moduleId: id, version: '1.0.0', displayName: 'Withdrawable review' }),
    rulesJson: serializeRules({
      ...emptyRules,
      rules: [{ id: 'r1', when: 'true', reason: 'Low', outcomeCode: 'LOW' }],
    }),
    scenariosJson: JSON.stringify([{ name: 'Case 1', values: [], settings: [], expectedOutcome: 'LOW' }]),
    latestReview: { revision: 3, submittedAtUtc: '2026-12-15T18:00:00Z', ...latestReview },
  };
}

function authorPage() {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
}

it('lets the author withdraw a pending revision after confirming, which restores editing', async () => {
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: reviewDraft('withdraw-draft', { status: 'InReview' }),
  } as never);
  vi.mocked(withdrawGuidedModuleSubmission).mockResolvedValue({
    data: {
      revision: 3,
      status: 'Withdrawn',
      submittedAtUtc: '2026-12-15T18:00:00Z',
      decidedAtUtc: '2026-12-15T18:09:00Z',
    },
  } as never);
  await atHash('#authoring/draft:withdraw-draft', async () => {
    authorPage();
    expect(await screen.findByRole('heading', { level: 2, name: 'Withdrawable review' })).toBeTruthy();
    expect(screen.queryByLabelText('Module name')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Withdraw from review' }));
    expect(screen.getByRole('heading', { name: 'Withdraw revision 3 from review?' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Keep in review' }));
    expect(screen.queryByRole('heading', { name: 'Withdraw revision 3 from review?' })).toBeNull();
    expect(withdrawGuidedModuleSubmission).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Withdraw from review' }));
    fireEvent.click(screen.getByRole('button', { name: 'Withdraw' }));
    expect(await screen.findByText(/You withdrew revision 3 from review/)).toBeTruthy();
    expect(withdrawGuidedModuleSubmission).toHaveBeenCalledWith({ path: { id: 'withdraw-draft', revision: 3 } });
    expect((screen.getByLabelText('Module name') as HTMLInputElement).disabled).toBe(false);
    expect(screen.queryByText(/Submitted as revision 3/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Withdraw from review' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Save' })).toBeTruthy();
  });
});

it('submits a withdrawn revision again unchanged by saving it as a new revision first', async () => {
  const withdrawn = reviewDraft('resubmit-draft', { status: 'Withdrawn', decidedAtUtc: '2026-12-15T18:09:00Z' });
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: withdrawn } as never);
  vi.mocked(editGuidedModuleDraft).mockResolvedValue({ data: { ...withdrawn, revision: 4 } } as never);
  vi.mocked(submitGuidedModuleRules).mockResolvedValue({ data: { revision: 4 } } as never);
  await atHash('#authoring/draft:resubmit-draft', async () => {
    authorPage();
    expect(await screen.findByText(/You withdrew revision 3 from review/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByText(/Submitted as revision 4/)).toBeTruthy();
    expect(vi.mocked(editGuidedModuleDraft).mock.calls[0]?.[0]).toMatchObject({
      path: { id: 'resubmit-draft' },
      body: { expectedRevision: 3 },
    });
    expect(vi.mocked(submitGuidedModuleRules).mock.calls[0]?.[0]).toMatchObject({
      path: { id: 'resubmit-draft' },
      body: { expectedRevision: 4 },
    });
  });
});

it('shows where a review stands when the withdrawal is refused because the reviewer already decided', async () => {
  vi.mocked(getGuidedModuleDraft)
    .mockResolvedValueOnce({ data: reviewDraft('raced-draft', { status: 'InReview' }) } as never)
    .mockResolvedValue({ data: reviewDraft('raced-draft', { status: 'Approved' }) } as never);
  vi.mocked(withdrawGuidedModuleSubmission).mockResolvedValue({
    error: { detail: 'This submitted revision is no longer waiting for review.' },
  } as never);
  await atHash('#authoring/draft:raced-draft', async () => {
    authorPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Withdraw from review' }));
    fireEvent.click(screen.getByRole('button', { name: 'Withdraw' }));
    expect(await screen.findByText('This submitted revision is no longer waiting for review.')).toBeTruthy();
    expect(await screen.findByText(/Approved and in use/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Withdraw from review' })).toBeNull();
    expect(await screen.findByRole('heading', { level: 2, name: 'Withdrawable review' })).toBeTruthy();
    expect(screen.queryByLabelText('Module name')).toBeNull();
  });
});

it('opens a new module without storing anything until the author saves', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({
    data: [{ adapterKey: 'foresite', displayName: 'ForeSite', externalSources: [] }],
  } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  await atHash('#authoring/new', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.change(await screen.findByLabelText('Name'), { target: { value: 'Well Check' } });
    fireEvent.change(await screen.findByLabelText('Provider'), { target: { value: 'foresite' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create' }));
    expect(await screen.findByRole('button', { name: 'Save' })).toBeTruthy();
    expect(vi.mocked(createGuidedModuleDraft)).not.toHaveBeenCalled();
  });
});

it('titles the new module form below the page title and offers the way back', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  await atHash('#authoring/new', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByRole('heading', { level: 2, name: 'New module' })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'All modules' }).getAttribute('href')).toBe('#authoring');
  });
});

it('says why Save is unavailable while a rule is incomplete', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd5',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d5', version: '1.0.0', displayName: 'Half done' }),
      rulesJson: serializeRules({ ...emptyRules, rules: [{ id: 'r1', when: '', reason: '', outcomeCode: '' }] }),
    },
  } as never);
  await atHash('#authoring/draft:d5', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    fireEvent.change(await screen.findByLabelText(/^When/), { target: { value: 'true' } });
    expect(await screen.findByText('To save, fix what is marked in rules.')).toBeTruthy();
    expect((screen.getByRole('button', { name: 'Save' }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByRole('button', { name: /^Rules/ }).textContent).toContain('Needs attention');
    expect(screen.getByRole('button', { name: /^Settings/ }).textContent).not.toContain('Needs attention');
  });
});

it('asks before leaving with unsaved edits and not once they are saved', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'dg',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.dg', version: '1.0.0', displayName: 'Guarded' }),
      rulesJson: serializeRules({ ...emptyRules, rules: [{ id: 'r1', when: '', reason: '', outcomeCode: '' }] }),
    },
  } as never);
  const reloadPrompted = () => {
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event.defaultPrevented;
  };
  await atHash('#authoring/draft:dg', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    expect(reloadPrompted()).toBe(false);
    fireEvent.change(await screen.findByLabelText(/^When/), { target: { value: 'true' } });
    expect(reloadPrompted()).toBe(true);
  });
  cleanup();
  expect(reloadPrompted()).toBe(false);
});

it('shows the reason and outcome code of an unfinished rule, marked required, with a code error', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd6',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d6', version: '1.0.0', displayName: 'Unfinished' }),
      rulesJson: serializeRules({
        ...emptyRules,
        rules: [{ id: 'r1', when: 'true', reason: '', outcomeCode: '_BAD' }],
      }),
    },
  } as never);
  await atHash('#authoring/draft:d6', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    expect(((await screen.findByLabelText(/^Reason(?! code)/)) as HTMLInputElement).required).toBe(true);
    expect((screen.getByLabelText(/^Outcome code/) as HTMLInputElement).required).toBe(true);
    expect(screen.getByText(/Start with a capital letter/)).toBeTruthy();
  });
});

it('lets the author rename a rule, flagging an invalid or repeated name', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd7',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d7', version: '1.0.0', displayName: 'Rename' }),
      rulesJson: serializeRules({
        ...emptyRules,
        rules: [
          { id: 'r1', when: 'true', reason: 'a', outcomeCode: 'A' },
          { id: 'r2', when: 'true', reason: 'b', outcomeCode: 'B' },
        ],
      }),
    },
  } as never);
  await atHash('#authoring/draft:d7', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    fireEvent.click((await screen.findAllByText('Edit rule'))[0]);
    const name = (await screen.findAllByLabelText('Name'))[0];
    fireEvent.change(name, { target: { value: 'bad name' } });
    expect(await screen.findByText(/Use letters, digits and underscores/)).toBeTruthy();
    fireEvent.change(name, { target: { value: 'r2' } });
    expect((await screen.findAllByText(/already used/)).length).toBeGreaterThan(0);
    fireEvent.change(name, { target: { value: 'low_rate' } });
    expect(screen.queryByText(/already used/)).toBeNull();
  });
});

it('lays out an unfinished rule as condition, what it does, then wording', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd8',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d8', version: '1.0.0', displayName: 'Order' }),
      rulesJson: serializeRules({ ...emptyRules, rules: [{ id: 'r1', when: '', reason: '', outcomeCode: '' }] }),
    },
  } as never);
  await atHash('#authoring/draft:d8', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    const when = await screen.findByLabelText(/^When/);
    const action = screen.getByText('What it does');
    const wording = screen.getByText('Wording and codes');
    const follows = (a: Node, b: Node) => Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
    expect(follows(when, action)).toBe(true);
    expect(follows(action, wording)).toBe(true);
    expect(follows(action, screen.getByLabelText('Alarm'))).toBe(true);
  });
});

it('after submitting for review, links straight to it for a reviewer, with no link for an author who cannot review', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(submitGuidedModuleRules).mockResolvedValue({ data: { revision: 3 } } as never);
  const draft = {
    id: 'd20',
    revision: 2,
    manifestJson: JSON.stringify({ moduleId: 'authoring.d20', version: '1.0.0', displayName: 'Submit me' }),
    rulesJson: serializeRules({
      ...emptyRules,
      rules: [{ id: 'r1', when: 'true', reason: 'Low', outcomeCode: 'LOW' }],
    }),
    scenariosJson: JSON.stringify([{ name: 'Case 1', values: [], settings: [], expectedOutcome: 'LOW' }]),
  };
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({ data: draft } as never);
  await atHash('#authoring/draft:d20', async () => {
    render(
      <ModuleAuthoringWorkspace
        permissions={['logic.authoring.manage', 'logic.authoring.review']}
        onRefresh={async () => {}}
      />,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByText(/Submitted as revision 3/)).toBeTruthy();
    const link = (await screen.findByRole('link', { name: 'Open for review' })) as HTMLAnchorElement;
    expect(link.getAttribute('href')).toBe('#authoring/d20%2F3');
  });
});

it('offers no review link after submitting when the author cannot open Reviews', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(submitGuidedModuleRules).mockResolvedValue({ data: { revision: 5 } } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd21',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d21', version: '1.0.0', displayName: 'Submit me too' }),
      rulesJson: serializeRules({
        ...emptyRules,
        rules: [{ id: 'r1', when: 'true', reason: 'Low', outcomeCode: 'LOW' }],
      }),
      scenariosJson: JSON.stringify([{ name: 'Case 1', values: [], settings: [], expectedOutcome: 'LOW' }]),
    },
  } as never);
  await atHash('#authoring/draft:d21', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Submit for review' }));
    expect(await screen.findByText(/Submitted as revision 5/)).toBeTruthy();
    expect(screen.queryByRole('link', { name: 'Open for review' })).toBeNull();
  });
});

it('opens an approved version read-only and offers a new version instead of editing', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({
    data: [{ moduleId: 'authoring.d9', version: '1.0.0' }],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd9',
      revision: 2,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d9', version: '1.0.0', displayName: 'Approved one' }),
      rulesJson: serializeRules(emptyRules),
    },
  } as never);
  vi.mocked(createGuidedModuleDraftVersion).mockResolvedValue({ data: { id: 'd10' } } as never);
  await atHash('#authoring/draft:d9', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByText(/Approved and in use/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Submit for review' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Create new version' }));
    await waitFor(() => expect(window.location.hash).toBe('#authoring/draft%3Ad10'));
    expect(createGuidedModuleDraftVersion).toHaveBeenCalledWith({ path: { id: 'd9' } });
  });
});

it('copies an approved module into a new, separate module and says what it was copied from (gap 11)', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [{ moduleId: 'authoring.d30', version: '1.0.0' }] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd30',
      revision: 2,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d30', version: '1.0.0', displayName: 'SPM band check' }),
      rulesJson: serializeRules(emptyRules),
    },
  } as never);
  vi.mocked(copyGuidedModuleDraftAsNewModule).mockResolvedValue({ data: { id: 'd31' } } as never);
  await atHash('#authoring/draft:d30', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByRole('button', { name: 'Create new version' })).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Copy as new module' }));
    await waitFor(() => expect(window.location.hash).toBe('#authoring/draft%3Ad31'));
    expect(copyGuidedModuleDraftAsNewModule).toHaveBeenCalledWith({ path: { id: 'd30' } });
    expect(createGuidedModuleDraftVersion).not.toHaveBeenCalledWith({ path: { id: 'd30' } });
  });
  cleanup();
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd31',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d31', version: '1.0.0', displayName: 'SPM band check copy' }),
      rulesJson: serializeRules(emptyRules),
      origin: { kind: 'Module', sourceId: 'authoring.d30', sourceTitle: 'SPM band check', sourceVersion: '1.0.0' },
    },
  } as never);
  await atHash('#authoring/draft:d31', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByText(/Copied from SPM band check 1\.0\.0/)).toBeTruthy();
  });
});

it('tells the author that renaming a new version keeps it the same module (gap 11)', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({
    data: [{ moduleId: 'authoring.d40', version: '1.0.0', displayName: 'SPM band check' }],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd41',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d40', version: '1.0.1', displayName: 'SPM band check' }),
      rulesJson: serializeRules(emptyRules),
    },
  } as never);
  await atHash('#authoring/draft:d41', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const name = await screen.findByLabelText('Module name');
    await waitFor(() => expect((name as HTMLInputElement).disabled).toBe(false));
    expect(screen.queryByText(/Renaming keeps this the module/)).toBeNull();
    fireEvent.change(name, { target: { value: 'SPM band check test' } });
    expect(await screen.findByText(/Renaming keeps this the module SPM band check/)).toBeTruthy();
  });
});

it('lets the author rename an open draft, flags a collision with another of their own drafts, but not itself', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      { id: 'd11', revision: 1, manifestJson: JSON.stringify({ displayName: 'Rename me' }) },
      { id: 'd12', revision: 1, manifestJson: JSON.stringify({ displayName: 'Taken name' }) },
    ],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd11',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d11', version: '1.0.0', displayName: 'Rename me' }),
      rulesJson: serializeRules(emptyRules),
    },
  } as never);
  await atHash('#authoring/draft:d11', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const name = await screen.findByLabelText('Module name');
    expect((name as HTMLInputElement).value).toBe('Rename me');
    expect(screen.queryByText(/already have a module called/)).toBeNull();
    fireEvent.change(name, { target: { value: 'Taken name' } });
    expect(await screen.findByText(/already have a module called Taken name/)).toBeTruthy();
    fireEvent.change(name, { target: { value: 'Rename me' } });
    expect(screen.queryByText(/already have a module called/)).toBeNull();
  });
});

it("does not call the inherited name of a new version taken, but still flags another module's name", async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({
    data: [
      {
        id: 'd20',
        revision: 1,
        manifestJson: JSON.stringify({ moduleId: 'authoring.d20', version: '1.0.0', displayName: 'Pump check' }),
      },
      {
        id: 'd21',
        revision: 1,
        manifestJson: JSON.stringify({ moduleId: 'authoring.d20', version: '1.0.1', displayName: 'Pump check' }),
      },
      {
        id: 'd22',
        revision: 1,
        manifestJson: JSON.stringify({ moduleId: 'authoring.d22', version: '1.0.0', displayName: 'Other module' }),
      },
    ],
  } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd21',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d20', version: '1.0.1', displayName: 'Pump check' }),
      rulesJson: serializeRules(emptyRules),
    },
  } as never);
  await atHash('#authoring/draft:d21', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const name = await screen.findByLabelText('Module name');
    expect((name as HTMLInputElement).value).toBe('Pump check');
    expect(screen.queryByText(/already have a module called/)).toBeNull();
    fireEvent.change(name, { target: { value: 'Other module' } });
    expect(await screen.findByText(/already have a module called Other module/)).toBeTruthy();
  });
});

it('marks When as required on every rule, says so on an empty one, and clears the message once a condition is typed', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd30',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.d30', version: '1.0.0', displayName: 'When check' }),
      rulesJson: serializeRules({
        ...emptyRules,
        rules: [
          { id: 'r1', when: '', reason: 'x', outcomeCode: 'A' },
          { id: 'r2', when: 'true', reason: 'x', outcomeCode: 'B' },
        ],
      }),
    },
  } as never);
  await atHash('#authoring/draft:d30', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByText('Rules'));
    const [empty, filled] = await screen.findAllByLabelText(/^When/);
    // The mark says Save needs the field, filled or not; the message says this one is still empty.
    expect(filled.closest('.ui-field')?.querySelector('.ui-field-mark-required')).not.toBeNull();
    expect(empty.closest('.ui-field')?.querySelector('.ui-field-mark-required')).not.toBeNull();
    expect(screen.getAllByText('Enter a condition.')).toHaveLength(1);
    fireEvent.change(empty, { target: { value: 'true' } });
    expect(screen.queryByText('Enter a condition.')).toBeNull();
    expect(document.querySelectorAll('.authoring-expression .ui-field-mark-required').length).toBeGreaterThan(0);
  });
});

const lowFillageRules = {
  ...emptyRules,
  rules: [{ id: 'Low', when: 'PumpFillage < 65', reason: 'Pump fillage is low.', outcomeCode: 'LOW_FILLAGE' }],
};

it('approves the immutable package shown to the reviewer', async () => {
  const packageSha256 = 'a'.repeat(64);
  vi.mocked(getGuidedModuleSubmission).mockResolvedValue({
    data: {
      draftId: 'draft-2',
      revision: 3,
      packageSha256,
      rulesJson: serializeRules(lowFillageRules),
      rulesEvidenceJson: JSON.stringify([
        { name: 'Low sample', values: { PumpFillage: 60 }, outcomeCode: 'LOW_FILLAGE', ruleId: 'Low', proposal: null },
      ]),
    },
  } as never);
  vi.mocked(approveGuidedModuleSubmission).mockResolvedValue({ data: { isEnabled: true } } as never);
  const refresh = vi.fn(async () => {});
  render(<ModuleReview canApprove initialReviewReference="draft-2/3" onRefresh={refresh} />);
  // The reviewer sees the submitted rule and the outcome its sample produced.
  expect(await screen.findByRole('cell', { name: 'PumpFillage < 65' })).toBeTruthy();
  expect(screen.getByRole('row', { name: /^Low sample 60 LOW_FILLAGE/ })).toBeTruthy();
  fireEvent.change(screen.getByLabelText('Approval reason'), { target: { value: 'Reviewed sample evidence' } });
  fireEvent.click(screen.getByRole('button', { name: 'Approve module' }));
  await screen.findByText('Module approved. Publication continues in the module catalog.');
  expect(approveGuidedModuleSubmission).toHaveBeenCalledWith({
    path: { id: 'draft-2', revision: 3 },
    body: { packageSha256, reason: 'Reviewed sample evidence' },
  });
  expect(refresh).toHaveBeenCalledOnce();
});

it('returns an immutable submitted revision to the author with required feedback', async () => {
  const draftId = '9e262e35-9452-46ee-932d-1e44c2f0f9da';
  vi.mocked(getGuidedModuleSubmission).mockResolvedValue({
    data: {
      draftId,
      revision: 4,
      status: 'InReview',
      reviewedManifestJson: '{"displayName":"Needs limits"}',
      rulesJson: serializeRules(emptyRules),
      rulesEvidenceJson: '[]',
    },
  } as never);
  vi.mocked(requestGuidedModuleSubmissionChanges).mockResolvedValue({
    data: {
      revision: 4,
      status: 'ChangesRequested',
      submittedAtUtc: '2026-12-15T18:00:00Z',
      decidedAtUtc: '2026-12-15T18:05:00Z',
      decisionBy: 'FIELD\\reviewer',
      reason: 'Add a maximum step change and a boundary scenario.',
    },
  } as never);
  const refresh = vi.fn(async () => {});
  render(<ModuleReview canApprove={false} initialReviewReference={`${draftId}/4`} onRefresh={refresh} />);
  fireEvent.change(await screen.findByLabelText(/^Changes needed/), {
    target: { value: 'Add a maximum step change and a boundary scenario.' },
  });
  fireEvent.click(screen.getByRole('button', { name: 'Request changes' }));
  expect(await screen.findByText(/Changes were sent back to the author/)).toBeTruthy();
  expect(requestGuidedModuleSubmissionChanges).toHaveBeenCalledWith({
    path: { id: draftId, revision: 4 },
    body: { reason: 'Add a maximum step change and a boundary scenario.' },
  });
  expect(screen.queryByRole('button', { name: 'Request changes' })).toBeNull();
  expect(refresh).toHaveBeenCalledOnce();
});

it('tells the reviewer the author withdrew a revision and offers no decision on it', async () => {
  vi.mocked(getGuidedModuleSubmission).mockResolvedValue({
    data: {
      draftId: 'withdrawn-review',
      revision: 2,
      status: 'Withdrawn',
      reviewedManifestJson: '{"displayName":"Taken back"}',
      rulesJson: serializeRules(lowFillageRules),
      rulesEvidenceJson: '[]',
    },
  } as never);
  render(<ModuleReview canApprove initialReviewReference="withdrawn-review/2" onRefresh={async () => {}} />);
  expect(await screen.findByText('The author withdrew this revision from review before a decision.')).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Request changes' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Approve module' })).toBeNull();
});

it('reloads a review whose decision is refused, so a withdrawal by the author shows instead of stale actions', async () => {
  const pending = {
    draftId: 'raced-review',
    revision: 5,
    status: 'InReview',
    reviewedManifestJson: '{"displayName":"Raced"}',
    rulesJson: serializeRules(lowFillageRules),
    rulesEvidenceJson: '[]',
  };
  vi.mocked(getGuidedModuleSubmission)
    .mockResolvedValueOnce({ data: pending } as never)
    .mockResolvedValue({ data: { ...pending, status: 'Withdrawn' } } as never);
  vi.mocked(requestGuidedModuleSubmissionChanges).mockResolvedValue({ error: { status: 409 } } as never);
  const refresh = vi.fn(async () => {});
  render(<ModuleReview canApprove={false} initialReviewReference="raced-review/5" onRefresh={refresh} />);
  fireEvent.change(await screen.findByLabelText(/^Changes needed/), { target: { value: 'Tighten the limit.' } });
  fireEvent.click(screen.getByRole('button', { name: 'Request changes' }));
  expect(await screen.findByText('The author withdrew this revision from review before a decision.')).toBeTruthy();
  expect(screen.getByText(/The operation could not be completed/)).toBeTruthy();
  expect(screen.queryByRole('button', { name: 'Request changes' })).toBeNull();
  expect(refresh).not.toHaveBeenCalled();
});

it('lists the exact submitted revision for reviewers and opens its evidence', async () => {
  const id = '8f52644a-daa0-4d1b-8949-cb20942b4dc8';
  vi.mocked(listPendingGuidedModuleSubmissions).mockResolvedValue({
    data: [{ draftId: id, revision: 3, displayName: 'Submitted name', submittedAtUtc: '2026-11-12T15:00:00Z' }],
  } as never);
  vi.mocked(getGuidedModuleSubmission).mockResolvedValue({
    data: {
      draftId: id,
      revision: 3,
      reviewedManifestJson: '{"displayName":"Submitted name"}',
      rulesJson: serializeRules(lowFillageRules),
      rulesEvidenceJson: '[]',
    },
  } as never);
  await atHash('#authoring', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.review']} onRefresh={async () => {}} />);
    const pending = await screen.findByRole('link', { name: 'Submitted name' });
    expect(vi.mocked(listPendingGuidedModuleSubmissions)).toHaveBeenLastCalledWith({
      query: { offset: 0, limit: 26 },
      signal: expect.any(AbortSignal) as AbortSignal,
    });
    expect(screen.queryByRole('link', { name: 'New module' })).toBeNull();
    window.history.replaceState(null, '', pending.getAttribute('href'));
    fireEvent(window, new HashChangeEvent('hashchange'));
    expect(await screen.findByRole('heading', { name: 'Submitted name' })).toBeTruthy();
    expect(vi.mocked(getGuidedModuleSubmission)).toHaveBeenLastCalledWith({
      path: { id, revision: 3 },
      signal: expect.any(AbortSignal) as AbortSignal,
    });
    expect(screen.queryByRole('button', { name: 'Approve module' })).toBeNull();
    expect(screen.getByRole('link', { name: 'Back to reviews' }).getAttribute('href')).toBe('#authoring/reviews');
  });
});

it('treats no returned input checks as unverified compatibility rather than failure or success', async () => {
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({
    data: { inputs: [] },
  } as never);
  const fetch = vi.fn(
    async () =>
      new Response(
        JSON.stringify([
          { id: 'asset-1', name: 'Sample rod pump', isActive: true, ownerConnectionId: 'source', path: [] },
        ]),
      ),
  );
  vi.stubGlobal('fetch', fetch);
  try {
    render(<GuidedLivePreview draftId="draft-no-checks" revision={1} inputs={[]} onSaveScenario={() => {}} />);
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'pump' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    const assets = await screen.findByRole('combobox', { name: 'Asset' });
    fireEvent.change(assets, { target: { value: 'asset-1' } });
    expect(await screen.findByText(/No input checks were returned for this asset/i)).toBeTruthy();
    expect(screen.queryByText(/satisfies all checked input requirements/i)).toBeNull();
    expect(screen.queryByText('Could not check this asset.')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Check again' }));
    await waitFor(() => expect(checkGuidedModuleAssetCompatibility).toHaveBeenCalledTimes(2));
    expect(screen.getByText(/No input checks were returned for this asset/i)).toBeTruthy();
    expect(checkGuidedModuleAssetCompatibility).toHaveBeenCalledWith({
      path: { id: 'draft-no-checks' },
      body: { expectedRevision: 1, assetId: 'asset-1' },
      signal: expect.any(AbortSignal) as AbortSignal,
    });
  } finally {
    vi.unstubAllGlobals();
  }
});

it('says an asset without one active source cannot be checked, instead of a generic failure', async () => {
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({
    error: { code: 'GUIDED_LIVE_SOURCE_UNAVAILABLE' },
  } as never);
  const fetch = vi.fn(
    async () =>
      new Response(
        JSON.stringify([{ id: 'asset-9', name: 'Demo well', isActive: true, ownerConnectionId: 'source', path: [] }]),
      ),
  );
  vi.stubGlobal('fetch', fetch);
  try {
    render(<GuidedLivePreview draftId="draft-no-source" revision={1} inputs={[]} onSaveScenario={() => {}} />);
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'demo' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'Asset' }), { target: { value: 'asset-9' } });
    expect(await screen.findByText(/no single active imported source/i)).toBeTruthy();
    expect(screen.queryByText('Could not check this asset.')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Check again' })).toBeNull();
  } finally {
    vi.unstubAllGlobals();
  }
});

it('states how old a stale reading is, the limit, and the smallest allowance that would accept it', async () => {
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({
    data: {
      inputs: [
        {
          inputId: 'in1',
          quantity: 'PumpFillage',
          status: 'Rejected',
          reasonCode: 'EXECUTION_INPUT_STALE',
          ageSeconds: 94608000,
          maximumAgeSeconds: 900,
        },
      ],
    },
  } as never);
  const fetch = vi.fn(
    async () =>
      new Response(
        JSON.stringify([{ id: 'asset-9', name: 'Demo well', isActive: true, ownerConnectionId: 'source', path: [] }]),
      ),
  );
  vi.stubGlobal('fetch', fetch);
  try {
    render(<GuidedLivePreview draftId="draft-stale" revision={1} inputs={[]} onSaveScenario={() => {}} />);
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'demo' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'Asset' }), { target: { value: 'asset-9' } });
    expect(
      await screen.findByText(/reading is 3 years old; the module accepts 15 minutes.*at least 94608000 seconds/),
    ).toBeTruthy();
  } finally {
    vi.unstubAllGlobals();
  }
});

it('names the reading that stopped a live preview and shows what its provider said (gap 42)', async () => {
  const said = 'Failed to execute UIS command GETSPDATA on well 10 (UNIT05.UIS::AEPOC_00001).';
  vi.stubGlobal(
    'fetch',
    vi.fn(
      async () =>
        new Response(
          JSON.stringify([{ id: 'w1', name: 'Well 7', isActive: true, ownerConnectionId: 'source', path: [] }]),
        ),
    ),
  );
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({
    data: {
      inputs: [
        {
          inputId: 'pumpoff',
          quantity: 'SetPoints:POLoadSP',
          status: 'Unavailable',
          reasonCode: 'FORESITE_SETPOINTS_ERROR',
          providerMessage: said,
        },
      ],
    },
  } as never);
  vi.mocked(previewGuidedModuleRulesWithLiveInputs).mockResolvedValue({
    data: {
      failureCode: 'FORESITE_SETPOINTS_ERROR',
      failureInputId: 'pumpoff',
      failureProviderMessage: said,
      readings: [],
    },
  } as never);
  try {
    render(
      <GuidedLivePreview
        draftId="d-gap42"
        revision={1}
        inputs={[{ id: 'pumpoff', quantity: 'SetPoints:POLoadSP', name: 'Pump-off setpoint' }]}
        onSaveScenario={() => {}}
      />,
    );
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'well' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'Asset' }), { target: { value: 'w1' } });
    // The asset check already says why the reading could not be verified.
    expect(await screen.findByText(new RegExp('The provider said: ' + said.replace(/[.()]/g, '\\$&')))).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Run live preview' }));
    expect(await screen.findByText('Stopped at Pump-off setpoint.')).toBeTruthy();
    expect(screen.getAllByText(new RegExp(said.replace(/[.()]/g, '\\$&')))).toHaveLength(2);
  } finally {
    vi.unstubAllGlobals();
  }
});

it('says which unit a reading came in when it stops a live preview for its unit (gap 62)', async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(
      async () =>
        new Response(
          JSON.stringify([{ id: 'w1', name: 'Well 7', isActive: true, ownerConnectionId: 'source', path: [] }]),
        ),
    ),
  );
  const units = { reported: 'second', declared: 's' };
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({
    data: {
      inputs: [
        { inputId: 'run', quantity: 'TMRUNT', status: 'Rejected', reasonCode: 'EXECUTION_INPUT_UNIT_MISMATCH', units },
      ],
    },
  } as never);
  vi.mocked(previewGuidedModuleRulesWithLiveInputs).mockResolvedValue({
    data: {
      failureCode: 'EXECUTION_INPUT_UNIT_MISMATCH',
      failureInputId: 'run',
      failureUnits: units,
      readings: [
        {
          inputId: 'run',
          quantity: 'TMRUNT',
          value: 78660,
          unit: 'second',
          timestampUtc: '2026-12-28T05:00:00Z',
          quality: 'Good',
        },
      ],
    },
  } as never);
  try {
    render(
      <GuidedLivePreview
        draftId="d-gap62"
        revision={1}
        inputs={[{ id: 'run', quantity: 'TMRUNT', name: 'Run time today' }]}
        onSaveScenario={() => {}}
      />,
    );
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'well' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'Asset' }), { target: { value: 'w1' } });
    const said = /The reading came in second, but the module declares s\./;
    // The asset check already names both units.
    expect(await screen.findByText(said)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Run live preview' }));
    expect(await screen.findByText('Stopped at Run time today.')).toBeTruthy();
    expect(screen.getAllByText(said)).toHaveLength(2);
  } finally {
    vi.unstubAllGlobals();
  }
});

it('states the preview is read-only and saves a live run as a scenario with the observed outcome', async () => {
  const fetch = vi.fn(
    async () =>
      new Response(
        JSON.stringify([{ id: 'w1', name: 'Well 7', isActive: true, ownerConnectionId: 'source', path: [] }]),
      ),
  );
  vi.stubGlobal('fetch', fetch);
  vi.mocked(checkGuidedModuleAssetCompatibility).mockResolvedValue({ data: { inputs: [] } } as never);
  vi.mocked(previewGuidedModuleRulesWithLiveInputs).mockResolvedValue({
    data: {
      result: { outcomeCode: 'LOW_FILLAGE' },
      readings: [
        { inputId: 'fillage', quantity: 'PumpFillage', value: 55, unit: '%', timestampUtc: '2026-11-12T15:00:00Z' },
        { inputId: 'spm', quantity: 'SPM', value: null, unit: 'SPM', timestampUtc: '2026-11-12T14:00:00Z' },
      ],
    },
  } as never);
  const onSaveScenario = vi.fn();
  try {
    render(
      <GuidedLivePreview
        draftId="d"
        revision={1}
        inputs={[
          { id: 'fillage', quantity: 'PumpFillage', name: 'Pump fillage' },
          { id: 'spm', quantity: 'SPM', name: 'Strokes' },
        ]}
        onSaveScenario={onSaveScenario}
      />,
    );
    expect(screen.queryByText(/sample asset/i)).toBeNull();
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'well' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    fireEvent.change(await screen.findByRole('combobox', { name: 'Asset' }), { target: { value: 'w1' } });
    fireEvent.click(screen.getByRole('button', { name: 'Run live preview' }));
    expect(await screen.findByText(/^Data as of .*, Well 7$/)).toBeTruthy();
    expect(screen.getByText(/Some readings were unavailable/)).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Save as test scenario' }));
    expect(onSaveScenario).toHaveBeenCalledWith({
      name: 'Captured from Well 7, 2026-11-12',
      values: [{ name: 'Pump fillage', value: 55 }],
      settings: [],
      expectedOutcome: 'LOW_FILLAGE',
    });
    expect(fetch).toHaveBeenCalledTimes(1);
  } finally {
    vi.unstubAllGlobals();
  }
});

it('previews a saved revision with an imported well', async () => {
  const fetch = vi.fn(
    async () =>
      new Response(
        JSON.stringify([
          { id: 'manual', name: 'Manual well', isActive: true },
          { id: 'other', name: 'Other imported well', isActive: true, ownerConnectionId: 'source' },
          { id: 'imported', name: 'Imported well', isActive: true, ownerConnectionId: 'source' },
        ]),
      ),
  );
  vi.stubGlobal('fetch', fetch);
  const compatibility = vi.mocked(checkGuidedModuleAssetCompatibility);
  let resolvePrevious: (response: Awaited<ReturnType<typeof checkGuidedModuleAssetCompatibility>>) => void = () => {};
  compatibility
    .mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolvePrevious = resolve;
        }),
    )
    .mockResolvedValueOnce({
      data: { inputs: [{ inputId: 'fillage', quantity: 'PumpFillage', status: 'Satisfied' }] },
    } as never);
  vi.mocked(previewGuidedModuleRulesWithLiveInputs).mockResolvedValue({
    data: {
      result: { outcomeCode: 'NO_RULE_MATCHED' },
      readings: [
        {
          inputId: 'fillage',
          quantity: 'PumpFillage',
          value: 82,
          unit: '%',
          quality: 'Good',
          timestampUtc: '2026-11-12T15:00:00Z',
        },
      ],
    },
  } as never);
  try {
    render(
      <GuidedLivePreview
        draftId="live-draft"
        revision={3}
        inputs={[{ id: 'fillage', quantity: 'PumpFillage', name: 'Pump fillage' }]}
        onSaveScenario={() => {}}
      />,
    );
    fireEvent.change(screen.getByLabelText('Asset name or ID'), { target: { value: 'well' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find assets' }));
    const wells = await screen.findByRole('combobox', { name: 'Asset' });
    expect(screen.queryByRole('option', { name: 'Manual well' })).toBeNull();
    expect(compatibility).not.toHaveBeenCalled();
    fireEvent.change(wells, { target: { value: 'other' } });
    const previousRequest = compatibility.mock.lastCall?.[0];
    expect(previousRequest?.body.assetId).toBe('other');
    expect(screen.getByText('Checking this asset against the draft’s declared inputs…')).toBeTruthy();
    fireEvent.change(wells, { target: { value: 'imported' } });
    expect(previousRequest?.signal?.aborted).toBe(true);
    expect(compatibility).toHaveBeenLastCalledWith({
      path: { id: 'live-draft' },
      body: { expectedRevision: 3, assetId: 'imported' },
      signal: expect.any(AbortSignal) as AbortSignal,
    });
    expect(await screen.findByText('PumpFillage · Meets requirement')).toBeTruthy();
    await act(async () => {
      resolvePrevious({
        data: { inputs: [{ inputId: 'fillage', quantity: 'PumpFillage', status: 'Missing' }] },
      } as never);
    });
    expect(screen.queryByText('PumpFillage · Reading missing')).toBeNull();
    expect(screen.getByText('PumpFillage · Meets requirement')).toBeTruthy();
    const discover = vi.mocked(discoverGuidedModuleQuantities);
    const source = screen.getByLabelText('Quantity source');
    await screen.findByRole('option', { name: 'Point catalog' });
    const trendCatalog = {
      supported: true,
      quantities: [
        { quantity: 'PumpFillage', unit: '%', status: 'Observed' },
        { quantity: 'SPM', unit: 'SPM', status: 'Observed' },
        { quantity: 'AveragePumpFillage', status: 'NoSamples' },
      ],
    };
    discover.mockResolvedValueOnce({
      data: {
        supported: true,
        quantities: [{ quantity: 'RRLCYCTDY', status: 'Catalog' }],
        evidenceStatus: 'CatalogTruncated',
      },
    } as never);
    fireEvent.change(source, { target: { value: 'Points' } });
    expect(await screen.findByText(/RRLCYCTDY · In the provider catalog/)).toBeTruthy();
    expect(screen.getByText(/more points than are listed here/)).toBeTruthy();
    expect(discover.mock.lastCall?.[0].body).toMatchObject({ capability: 'Points' });
    discover.mockResolvedValueOnce({ data: trendCatalog } as never);
    fireEvent.change(source, { target: { value: 'WellTrend' } });
    const fillage = await screen.findByRole('option', { name: 'PumpFillage (%)' });
    expect(screen.queryByRole('option', { name: 'AveragePumpFillage' })).toBeNull();
    const quantity = screen.getByLabelText<HTMLSelectElement>('Historical quantity');
    fireEvent.change(quantity, { target: { value: 'SPM' } });
    expect(screen.getByText('Add this quantity to the draft to preview its trend.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Load history' })).toBeNull();
    fireEvent.change(quantity, { target: { value: 'PumpFillage' } });
    expect(fillage).toBeTruthy();
    const discoveryRequest = discover.mock.lastCall?.[0].body;
    expect(discoveryRequest).toMatchObject({ expectedRevision: 3, assetId: 'imported', capability: 'WellTrend' });

    const history = vi.mocked(previewGuidedModuleInputHistory);
    history.mockResolvedValueOnce({
      data: {
        quantity: 'PumpFillage',
        truncated: true,
        samples: [{ value: 79, unit: '%', quality: 'Unknown', timestampUtc: '2026-11-12T15:00:00Z' }],
      },
    } as never);
    fireEvent.click(screen.getByRole('button', { name: 'Load history' }));
    expect(await screen.findByText(/79 % · Unknown/)).toBeTruthy();
    expect(history.mock.lastCall?.[0].body).toEqual({
      expectedRevision: 3,
      assetId: 'imported',
      inputId: 'fillage',
      maximumSamples: 100,
      startUtc: discoveryRequest?.startUtc,
      endUtc: discoveryRequest?.endUtc,
    });

    fireEvent.change(screen.getByLabelText('Window ends at'), { target: { value: 'site' } });
    expect(screen.queryByText(/79 % · Unknown/)).toBeNull();
    expect(quantity.value).toBe('');
    expect(quantity.disabled).toBe(true);
    fireEvent.change(screen.getByLabelText('Window end at the site'), { target: { value: '2025-11-02T02:00' } });
    discover.mockResolvedValueOnce({ error: { code: 'GUIDED_HISTORY_SITE_TIME_UNRESOLVED' } } as never);
    fireEvent.change(screen.getByLabelText('Site time zone'), { target: { value: 'America/Chicago' } });
    expect(await screen.findByText(/That time is skipped or repeated/)).toBeTruthy();
    discover.mockResolvedValueOnce({ data: trendCatalog } as never);
    fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
    await screen.findByRole('option', { name: 'PumpFillage (%)' });
    fireEvent.change(quantity, { target: { value: 'PumpFillage' } });
    const siteWindow = { endLocal: '2025-11-02T02:00', timeZoneId: 'America/Chicago', durationMinutes: 240 };
    expect(discover.mock.lastCall?.[0].body).toMatchObject({ siteWindow });
    history.mockResolvedValueOnce({
      data: { quantity: 'PumpFillage', startUtc: '2025-11-02T04:00:00Z', endUtc: '2025-11-02T08:00:00Z', samples: [] },
    } as never);
    fireEvent.click(screen.getByRole('button', { name: 'Load history' }));
    expect(await screen.findByText('2025-11-02T08:00:00Z')).toBeTruthy();
    expect(history.mock.lastCall?.[0].body).toEqual({
      expectedRevision: 3,
      assetId: 'imported',
      inputId: 'fillage',
      maximumSamples: 100,
      siteWindow,
    });

    let finishOldWindow: (response: Awaited<ReturnType<typeof discoverGuidedModuleQuantities>>) => void = () => {};
    discover.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          finishOldWindow = resolve;
        }),
    );
    const requestCount = discover.mock.calls.length;
    fireEvent.change(screen.getByLabelText('History duration'), { target: { value: '1' } });
    await screen.findByText('Finding available quantities for this asset…');
    await waitFor(() => expect(discover).toHaveBeenCalledTimes(requestCount + 1));
    const oldWindowRequest = discover.mock.lastCall?.[0];
    expect(quantity.disabled).toBe(true);

    discover.mockResolvedValueOnce({
      data: {
        supported: true,
        quantities: [
          { quantity: 'TotalFluidRateInferred', unit: 'STB/d', status: 'Observed' },
          { quantity: 'OilRateInferred', unit: 'STB/d', status: 'Observed' },
        ],
      },
    } as never);
    fireEvent.change(source, { target: { value: 'DailyAverages' } });
    expect(quantity.value).toBe('');
    expect(screen.queryByText('2025-11-02T08:00:00Z')).toBeNull();
    await screen.findByRole('option', { name: 'TotalFluidRateInferred (STB/d)' });
    expect(oldWindowRequest?.signal?.aborted).toBe(true);
    await act(async () => finishOldWindow({ data: trendCatalog } as never));
    expect(screen.queryByRole('option', { name: 'PumpFillage (%)' })).toBeNull();
    fireEvent.change(quantity, { target: { value: 'OilRateInferred' } });
    expect(screen.getByRole('button', { name: 'Read last 7 days of production' })).toBeTruthy();
    fireEvent.change(quantity, { target: { value: 'TotalFluidRateInferred' } });
    const dailyRequest = discover.mock.lastCall?.[0].body;
    const daily = vi.mocked(previewGuidedModuleProductionDays);
    daily.mockResolvedValueOnce({
      data: {
        unit: 'STB/d',
        retrievedAtUtc: '2026-11-12T15:00:00Z',
        days: [
          { start: '2026-11-01T05:00:00Z', end: '2026-11-02T05:59:59Z', value: 0 },
          { start: '2026-11-02T00:00:00-06:00', end: '2026-11-02T23:59:59-06:00', value: null },
        ],
      },
    } as never);
    fireEvent.click(screen.getByRole('button', { name: 'Read last 7 days of production' }));
    expect(await screen.findByText(/0 STB\/d/)).toBeTruthy();
    expect(screen.getByText('2026-11-02T00:00:00-06:00')).toBeTruthy();
    expect(daily.mock.lastCall?.[0].body).toEqual({
      expectedRevision: 3,
      assetId: 'imported',
      startUtc: dailyRequest?.startUtc,
      endUtc: dailyRequest?.endUtc,
      quantity: 'TotalFluidRateInferred',
    });

    daily.mockResolvedValueOnce({
      data: { unit: 'STB/d', retrievedAtUtc: '2026-11-12T15:00:00Z', days: [] },
    } as never);
    fireEvent.change(quantity, { target: { value: 'OilRateInferred' } });
    fireEvent.click(screen.getByRole('button', { name: 'Read last 7 days of production' }));
    await waitFor(() => expect(daily.mock.lastCall?.[0].body).toMatchObject({ quantity: 'OilRateInferred' }));
    fireEvent.change(quantity, { target: { value: 'TotalFluidRateInferred' } });

    discover.mockResolvedValueOnce({
      data: {
        supported: true,
        quantities: [{ quantity: 'Oil', status: 'Reported' }],
        wellTest: { sampleDate: '2025-02-01T07:00:00-06:00', classification: 'RejectedTest' },
      },
    } as never);
    fireEvent.change(source, { target: { value: 'WellTest' } });
    expect(await screen.findByText('Oil · Reported on this test')).toBeTruthy();
    expect(screen.getByText('RejectedTest')).toBeTruthy();
    expect(screen.queryByLabelText('Historical quantity')).toBeNull();
    expect(screen.queryByText(/0 STB\/d/)).toBeNull();
    discover.mockResolvedValueOnce({
      data: {
        supported: true,
        evidenceStatus: 'ApplicabilityUnverified',
        quantities: [
          { quantity: 'MotorTemperature', status: 'NotServed' },
          { quantity: 'DischargePressure', status: 'InvalidReading' },
        ],
      },
    } as never);
    fireEvent.change(source, { target: { value: 'CurrentValues' } });
    expect(await screen.findByText(/is not proof that it applies to this asset/)).toBeTruthy();
    expect(screen.getByText('MotorTemperature · The provider does not serve this reading for this asset')).toBeTruthy();
    expect(screen.getByText('DischargePressure · Reading returned a value the provider could not accept')).toBeTruthy();
    expect(screen.queryByLabelText('Historical quantity')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Run live preview' }));
    expect(await screen.findByText(/PumpFillage · 82 % · Good/)).toBeTruthy();
    const draw = {
      clearRect: vi.fn(),
      beginPath: vi.fn(),
      moveTo: vi.fn(),
      lineTo: vi.fn(),
      stroke: vi.fn(),
    };
    const context = vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(draw as never);
    try {
      const current = {
        id: 'current',
        kind: 'CURRENT',
        capturedAtUtc: '2026-11-12T14:59:00Z',
        positionUnit: 'in',
        loadUnit: 'lb',
        position: [0, 12, 0],
        load: [2000, 3600, 2000],
      };
      vi.mocked(previewGuidedModuleSurfaceCards).mockResolvedValueOnce({
        data: {
          quality: 'Unknown',
          retrievedAtUtc: '2026-11-12T15:00:00Z',
          cards: [current, { ...current, id: 'full', kind: 'FULL', load: [2200, 4200, 2200] }],
        },
      } as never);
      const cards = screen.getByRole('button', { name: 'Read stored surface cards' });
      fireEvent.click(cards);
      expect(await screen.findByRole('img', { name: 'Surface card load by position' })).toBeTruthy();
      expect(screen.getByText(/Load 2000–3600 lb/)).toBeTruthy();
      expect(screen.getByText(/Quality Unknown/)).toBeTruthy();
      fireEvent.change(screen.getByLabelText('Surface card'), { target: { value: '1' } });
      expect(screen.getByText(/Load 2200–4200 lb/)).toBeTruthy();
      expect(draw.lineTo).toHaveBeenCalledTimes(4);
      vi.mocked(previewGuidedModuleSurfaceCards).mockResolvedValueOnce({ data: { cards: [] } } as never);
      fireEvent.click(cards);
      expect(await screen.findByText('The provider returned no stored surface cards.')).toBeTruthy();
      expect(screen.queryByRole('img', { name: 'Surface card load by position' })).toBeNull();
    } finally {
      context.mockRestore();
    }
  } finally {
    vi.unstubAllGlobals();
  }
});

it('switches between Workflow and Editor on the same draft, and will not leave unreadable text behind', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd5',
      revision: 1,
      manifestJson: JSON.stringify({ displayName: 'Editable', inputs: [] }),
      rulesJson: serializeRules(updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' })),
    },
  } as never);
  await atHash('#authoring/draft:d5', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByRole('tab', { name: 'Workflow' })).toBeTruthy();
    expect(screen.getByRole('tab', { name: 'Workflow' }).getAttribute('aria-selected')).toBe('true');
    fireEvent.click(screen.getByRole('tab', { name: 'Editor' }));
    const text = await screen.findByLabelText('Rules text');
    expect(window.localStorage.getItem('wsa.authoring.mode')).toBe('editor');
    const editor = EditorView.findFromDOM(text.closest<HTMLElement>('.cm-editor')!)!;
    act(() => editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: '{"rules": [' } }));
    fireEvent.click(screen.getByRole('tab', { name: 'Workflow' }));
    expect(await screen.findByText(/Stay in the editor until this is fixed/)).toBeTruthy();
    expect(screen.getByRole('tab', { name: 'Editor' }).getAttribute('aria-selected')).toBe('true');
    act(() => editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: '{"rules": []}' } }));
    fireEvent.click(screen.getByRole('tab', { name: 'Workflow' }));
    expect(await screen.findByRole('navigation', { name: 'Module outline' })).toBeTruthy();
  });
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

it('draws the draft in the Flow tab and opens the chosen step’s editor below the chart', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd60',
      revision: 1,
      manifestJson: JSON.stringify({ displayName: 'Charted', inputs: [] }),
      rulesJson: serializeRules(updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' })),
    },
  } as never);
  await atHash('#authoring/draft:d60', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    const tabs = await screen.findAllByRole('tab', { name: /^(Workflow|Flow|Editor)$/ });
    expect(tabs.map((tab) => tab.textContent)).toEqual(['Workflow', 'Flow', 'Editor']);
    fireEvent.click(screen.getByRole('tab', { name: 'Flow' }));
    expect(window.localStorage.getItem('wsa.authoring.mode')).toBe('flow');
    expect(screen.getByRole('tabpanel').className).toContain('authoring-workbench-body-flow');
    expect(screen.queryByRole('navigation', { name: 'Module outline' })).toBeNull();
    fireEvent.click(screen.getByRole('option', { name: 'Rule r1' }));
    const step = screen.getByRole('region', { name: 'r1' });
    expect(within(step).getByText('Feeds Result')).toBeTruthy();
    expect(within(step).getByText('Rule 1')).toBeTruthy();
    fireEvent.click(screen.getByRole('option', { name: 'Decision Result' }));
    expect(
      within(screen.getByRole('region', { name: 'Result' })).getByText(/This module makes one decision/),
    ).toBeTruthy();

    fireEvent.click(screen.getByRole('tab', { name: 'Editor' }));
    const text = await screen.findByLabelText('Rules text');
    const editor = EditorView.findFromDOM(text.closest<HTMLElement>('.cm-editor')!)!;
    act(() => editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: '{"rules": [' } }));
    fireEvent.click(screen.getByRole('tab', { name: 'Flow' }));
    expect(await screen.findByText(/Stay in the editor until this is fixed/)).toBeTruthy();
    expect(screen.getByRole('tab', { name: 'Editor' }).getAttribute('aria-selected')).toBe('true');
  });
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

it('adds steps from the Flow tab and chooses each new step in the chart', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd61',
      revision: 1,
      manifestJson: JSON.stringify({ displayName: 'Growing', inputs: [] }),
      rulesJson: serializeRules(updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' })),
    },
  } as never);
  await atHash('#authoring/draft:d61', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByRole('tab', { name: 'Flow' }));
    const bar = within(screen.getByRole('group', { name: 'Add a step' }));
    const form = (title: string) => {
      fireEvent.click(bar.getByRole('button', { name: title }));
      return within(screen.getByRole('group', { name: title }));
    };

    let add = form('Add a calculation');
    fireEvent.change(add.getByLabelText('Name'), { target: { value: 'meanFill' } });
    fireEvent.click(add.getByRole('button', { name: 'Add calculation' }));
    expect(screen.getByRole('option', { name: 'Derived meanFill' }).getAttribute('aria-selected')).toBe('true');
    expect(
      within(screen.getByRole('region', { name: 'meanFill' })).getByText('Not linked to any other step yet'),
    ).toBeTruthy();
    // Adding closes the form: the new step's editor is what shows.
    expect(screen.queryByRole('group', { name: 'Add a calculation' })).toBeNull();

    // The first decision names the one the module already makes, so the existing rule goes with it.
    add = form('Add a decision');
    fireEvent.change(add.getByLabelText('Decision name'), { target: { value: 'pump' } });
    fireEvent.click(add.getByRole('button', { name: 'Add decision' }));
    expect(screen.getByRole('option', { name: 'Decision pump' }).getAttribute('aria-selected')).toBe('true');
    add = form('Add a decision');
    fireEvent.change(add.getByLabelText('Decision name'), { target: { value: 'choke' } });
    fireEvent.click(add.getByRole('button', { name: 'Add decision' }));

    add = form('Add a rule');
    expect(add.getByLabelText<HTMLSelectElement>('Decision').value).toBe('choke');
    fireEvent.change(add.getByLabelText('Name'), { target: { value: 'r2' } });
    fireEvent.click(add.getByRole('button', { name: 'Add rule' }));
    expect(screen.getByRole('option', { name: 'Rule r2' }).getAttribute('aria-selected')).toBe('true');
    expect(within(screen.getByRole('region', { name: 'r2' })).getByText('Feeds choke')).toBeTruthy();
  });
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

it('brings the chosen step into view after a tap or an add, and leaves the page still for the arrow keys', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(listGuidedModuleDrafts).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'd62',
      revision: 1,
      manifestJson: JSON.stringify({ displayName: 'Reaching', inputs: [] }),
      rulesJson: serializeRules(updateRule(addRule(emptyRules, 'r1'), 0, { when: 'a > 1' })),
    },
  } as never);
  // jsdom draws nothing, so record which elements were asked to scroll into view.
  const revealed: string[] = [];
  const scrollIntoView = vi.fn(function (this: Element) {
    revealed.push(this.getAttribute('aria-label') ?? '');
  });
  Element.prototype.scrollIntoView = scrollIntoView;
  const chosen = () => revealed.filter((label) => !label.includes(' '));
  await atHash('#authoring/draft:d62', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    fireEvent.click(await screen.findByRole('tab', { name: 'Flow' }));

    fireEvent.click(screen.getByRole('option', { name: 'Rule r1' }));
    expect(chosen()).toEqual(['r1']);
    // Choosing the same step again leaves the page where it is.
    fireEvent.click(screen.getByRole('option', { name: 'Rule r1' }));
    expect(chosen()).toEqual(['r1']);

    fireEvent.keyDown(screen.getByRole('listbox'), { key: 'ArrowRight' });
    expect(screen.getByRole('option', { name: 'Rule r1' }).getAttribute('aria-selected')).toBe('false');
    expect(chosen()).toEqual(['r1']);

    fireEvent.click(
      within(screen.getByRole('group', { name: 'Add a step' })).getByRole('button', { name: 'Add a calculation' }),
    );
    const add = within(screen.getByRole('group', { name: 'Add a calculation' }));
    fireEvent.change(add.getByLabelText('Name'), { target: { value: 'meanFill' } });
    fireEvent.click(add.getByRole('button', { name: 'Add calculation' }));
    expect(chosen()).toEqual(['r1', 'meanFill']);
  });
  delete (Element.prototype as Partial<Element>).scrollIntoView;
  window.localStorage.clear();
  vi.unstubAllGlobals();
});

it('opens a code draft on its own page, with its source and no rules editor', async () => {
  vi.mocked(listGuidedModuleProviders).mockResolvedValue({ data: [] } as never);
  vi.mocked(listLogicModules).mockResolvedValue({ data: [] } as never);
  vi.mocked(getGuidedModuleDraft).mockResolvedValue({
    data: {
      id: 'code-draft',
      revision: 1,
      manifestJson: JSON.stringify({ moduleId: 'authoring.code', version: '1.0.0', displayName: 'Offline check' }),
      rulesJson: null,
      codeRuntime: 'Python',
      codeFiles: [{ path: 'module.py', text: 'def run(context):\n    return []' }],
    },
  } as never);
  await atHash('#authoring/draft:code-draft', async () => {
    render(<ModuleAuthoringWorkspace permissions={['logic.authoring.manage']} onRefresh={async () => {}} />);
    expect(await screen.findByRole('heading', { name: 'Source files (1)' })).toBeTruthy();
    expect(screen.getByText('Python code')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Update from project' })).toBeTruthy();
    expect(screen.queryByLabelText('Module name')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });
});

it('shows a reviewer the submitted source of a code module', async () => {
  vi.mocked(getGuidedModuleSubmission).mockResolvedValue({
    data: {
      draftId: 'code-draft',
      revision: 2,
      packageSha256: 'b'.repeat(64),
      reviewedManifestJson: JSON.stringify({
        moduleId: 'authoring.code',
        version: '1.0.0',
        displayName: 'Offline check',
      }),
      rulesJson: null,
      rulesEvidenceJson: '[]',
      codeFiles: [{ path: 'Module.cs', text: 'public sealed class Module { }' }],
    },
  } as never);
  render(<ModuleReview canApprove initialReviewReference="code-draft/2" onRefresh={async () => {}} />);
  expect(await screen.findByRole('heading', { name: 'Offline check' })).toBeTruthy();
  expect(screen.getByRole('region', { name: 'Source of Module.cs' }).textContent).toBe(
    'public sealed class Module { }',
  );
  expect(screen.queryByText('Unavailable')).toBeNull();
  expect(screen.getByRole('button', { name: 'Approve module' })).toBeTruthy();
});
