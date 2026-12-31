import { useEffect, useState } from 'react';
import { Download, Upload } from 'lucide-react';
import {
  getGuidedModuleDraft,
  listGuidedModuleProviders,
  listLogicModules,
  submitGuidedModuleCode,
  withdrawGuidedModuleSubmission,
} from '../api/generated/v1';
import type {
  GuidedModuleDraftResponse,
  GuidedProviderResponse,
  ModuleProjectImportResponse,
} from '../api/generated/v1';
import { ActionButton, ActionLink } from '../components/ActionButton';
import { ConfirmPanel, FormActions } from '../components/FormFields';
import { HelpText } from '../components/HelpText';
import { Notice } from '../components/Notice';
import { useProviderName } from '../components/providerNames';
import { t } from '../localization';
import { hashFor } from '../routing';
import { AuthoringCodeFiles, codeKindLabel } from './AuthoringCodeFiles';
import { AuthoringHeader } from './AuthoringHeader';
import type { AuthoringStage } from './AuthoringHeader';
import { ModuleProjectUpdate } from './ModuleProjectImport';
import { downloadModuleProject, problemDetail } from './moduleProjectTransfer';
import './authoringCode.css';

type Manifest = { displayName?: unknown; moduleId?: unknown; version?: unknown; requiredAdapterKey?: unknown };

const text = (value: unknown) => (typeof value === 'string' ? value : '');

function manifestOf(draft: GuidedModuleDraftResponse): Manifest {
  try {
    const parsed: unknown = JSON.parse(draft.manifestJson ?? '');
    return typeof parsed === 'object' && parsed !== null ? (parsed as Manifest) : {};
  } catch {
    return {};
  }
}

/**
 * A code draft: a .NET or Python module written offline and imported. Its source is shown read only, because it is
 * changed offline and brought back with Update from project, which saves the next revision once the server has built it.
 * It is submitted, withdrawn and reviewed like a draft built in the app; the reviewer reads the same source.
 */
export function AuthoringCodeDraft({
  draft: initial,
  canReview = false,
}: {
  draft: GuidedModuleDraftResponse;
  canReview?: boolean;
}) {
  const [draft, setDraft] = useState(initial);
  const [providers, setProviders] = useState<GuidedProviderResponse[]>([]);
  const providerName = useProviderName(providers);
  const [installed, setInstalled] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const [updating, setUpdating] = useState(false);
  const [updated, setUpdated] = useState<ModuleProjectImportResponse | null>(null);
  const [confirmingWithdraw, setConfirmingWithdraw] = useState(false);
  const manifest = manifestOf(draft);
  const name = text(manifest.displayName) || t('flow.untitled');
  const adapterKey = text(manifest.requiredAdapterKey);
  const moduleId = text(manifest.moduleId);
  const version = text(manifest.version);

  useEffect(() => {
    const controller = new AbortController();
    void listGuidedModuleProviders({ signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted && data) setProviders(data);
      })
      .catch(() => undefined);
    if (moduleId)
      void listLogicModules({ query: { moduleId, limit: 100 }, signal: controller.signal })
        .then(({ data }) => {
          if (!controller.signal.aborted && data?.some((item) => item.version === version)) setInstalled(true);
        })
        .catch(() => undefined);
    return () => controller.abort();
  }, [adapterKey, moduleId, version]);

  const review = draft.latestReview;
  const current = review && review.revision === draft.revision ? review : null;
  const approved = installed || review?.status === 'Approved';
  const inReview = !approved && current?.status === 'InReview';
  // A reviewer's request for changes is answered with changed code, so the same revision is not submitted again.
  const changesRequested = !approved && current?.status === 'ChangesRequested';
  const withdrawn = !approved && current?.status === 'Withdrawn';

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setFailed(null);
    try {
      await action();
    } catch (error) {
      setFailed(error instanceof Error && error.message ? error.message : t('flow.codeRequestFailed'));
    } finally {
      setBusy(false);
    }
  }

  // The server's view wins over this page's after any change, including one that failed half way.
  async function reload() {
    if (!draft.id) return;
    const { data } = await getGuidedModuleDraft({ path: { id: draft.id } });
    if (data) setDraft(data);
  }

  const submit = () =>
    run(async () => {
      if (!draft.id || !draft.revision) return;
      setUpdated(null);
      const { data, error } = await submitGuidedModuleCode({
        path: { id: draft.id },
        body: { expectedRevision: draft.revision },
      });
      await reload();
      if (!data) throw new Error(problemDetail(error));
    });

  const withdraw = () =>
    run(async () => {
      setConfirmingWithdraw(false);
      if (!draft.id || !current?.revision) return;
      const { data, error } = await withdrawGuidedModuleSubmission({
        path: { id: draft.id, revision: current.revision },
      });
      await reload();
      if (!data) throw new Error(problemDetail(error));
    });

  const download = () =>
    run(async () => {
      if (!draft.id) return;
      const result = await downloadModuleProject(draft.id);
      if (!result.saved)
        throw new Error(
          result.problem
            ? t('flow.downloadRefused', { name, problem: result.problem })
            : t('flow.downloadFailed', { name }),
        );
    });

  const kind = codeKindLabel(draft.codeRuntime);
  const stage: AuthoringStage = approved
    ? 'approved'
    : inReview
      ? 'inReview'
      : changesRequested
        ? 'changesRequested'
        : 'draft';
  // What a code draft is and what its state means, said once under the name; the status beside it names the state.
  const stageNote = approved
    ? t('flow.codeApproved')
    : inReview
      ? t('flow.submitted', { revision: current?.revision ?? 0 })
      : withdrawn
        ? t('flow.codeWithdrawn', { revision: current?.revision ?? 0 })
        : null;
  return (
    <section className="authoring-workbench authoring-code-draft" aria-label={name}>
      <AuthoringHeader
        title={
          <h2 className="authoring-header-name" title={name}>
            {name}
          </h2>
        }
        provider={adapterKey ? providerName(adapterKey) : ''}
        kind={kind ?? undefined}
        version={version || undefined}
        stage={stage}
        note={<p>{[t('flow.codeIntro'), stageNote].filter(Boolean).join(' ')}</p>}
        actionNote={
          changesRequested ? (
            <HelpText id="authoring-code-submit-blocker">{t('flow.codeChangesHint')}</HelpText>
          ) : undefined
        }
        actions={
          <>
            <ActionButton label={t('flow.download')} icon={Download} disabled={busy} onClick={() => void download()} />
            {!approved && !inReview && (
              <ActionButton
                label={t('flow.codeUpdate')}
                icon={Upload}
                disabled={busy}
                aria-expanded={updating}
                onClick={() => {
                  setUpdated(null);
                  setUpdating(!updating);
                }}
              />
            )}
            {inReview && (
              <>
                <ActionButton
                  label={t('flow.withdraw')}
                  disabled={busy || confirmingWithdraw}
                  onClick={() => setConfirmingWithdraw(true)}
                />
                {canReview && draft.id && (
                  <ActionLink
                    href={hashFor('authoring', `${draft.id}/${current?.revision ?? 0}`)}
                    label={t('flow.goToReview')}
                    variant="secondary"
                  />
                )}
              </>
            )}
            {!approved && !inReview && (
              <ActionButton
                label={t('flow.submit')}
                variant="primary"
                busy={busy}
                disabled={busy || changesRequested}
                aria-describedby={changesRequested ? 'authoring-code-submit-blocker' : undefined}
                onClick={() => void submit()}
              />
            )}
          </>
        }
      >
        {changesRequested && current?.reason && (
          <Notice tone="info">
            {t('flow.changesRequested', { revision: current.revision ?? 0, reason: current.reason })}
          </Notice>
        )}
        {updated && (
          <Notice tone="success" onDismiss={() => setUpdated(null)}>
            <p>{t('flow.codeUpdated', { revision: updated.revision ?? 0 })}</p>
            {(updated.ignoredFiles ?? []).length > 0 && (
              <p>{t('flow.importIgnored', { files: (updated.ignoredFiles ?? []).join(', ') })}</p>
            )}
          </Notice>
        )}
        {failed && <Notice tone="error">{failed}</Notice>}
        {inReview && confirmingWithdraw && (
          <ConfirmPanel title={t('flow.withdrawTitle', { revision: current?.revision ?? 0 })} level={3} focusOnOpen>
            <p className="ui-section-hint">{t('flow.codeWithdrawBody')}</p>
            <FormActions>
              <ActionButton label={t('flow.withdrawNo')} onClick={() => setConfirmingWithdraw(false)} />
              <ActionButton variant="primary" label={t('flow.withdrawYes')} onClick={() => void withdraw()} />
            </FormActions>
          </ConfirmPanel>
        )}
      </AuthoringHeader>
      {updating && draft.id && typeof draft.revision === 'number' && (
        <ModuleProjectUpdate
          draftId={draft.id}
          revision={draft.revision}
          name={name}
          onCancel={() => setUpdating(false)}
          onUpdated={(result) => {
            setUpdating(false);
            setUpdated(result);
            void reload();
          }}
        />
      )}
      <AuthoringCodeFiles files={draft.codeFiles ?? []} />
    </section>
  );
}
