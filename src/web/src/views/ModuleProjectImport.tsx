import { useEffect, useRef, useState } from 'react';
import { importGuidedModuleProject, updateGuidedModuleCodeProject } from '../api/generated/v1';
import type { ModuleProjectImportResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
import { ContextLink } from '../components/ContextLink';
import { ConfirmPanel, FileField, FormActions } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import { hashFor } from '../routing';
import { isSecurityId } from '../security/identifiers';
import { MAXIMUM_PROJECT_BYTES, problemDetail } from './moduleProjectTransfer';

/** What the server answered for a project sent to it. */
type ProjectSent = { response?: Response; data?: ModuleProjectImportResponse; error?: unknown };

/**
 * Chooses a module project (.zip) and sends it, once at a time. A project the server refuses explains why in the
 * problem's detail; an answer that never arrived may still have been applied, so the author is told to check first.
 */
function ProjectUpload({
  title,
  hint,
  submit,
  working,
  expected,
  send,
  onDone,
  onCancel,
}: {
  title: string;
  hint: string;
  submit: string;
  working: string;
  /** The status a request that was applied answers with. */
  expected: number;
  send: (file: File, signal: AbortSignal) => Promise<ProjectSent>;
  onDone: (result: ModuleProjectImportResponse) => void;
  onCancel: () => void;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const pending = useRef(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);
  const tooLarge = !!file && file.size > MAXIMUM_PROJECT_BYTES;

  async function upload() {
    if (!file || file.size === 0 || tooLarge || pending.current) return;
    pending.current = true;
    setBusy(true);
    setError(null);
    const controller = new AbortController();
    request.current = controller;
    try {
      const result = await send(file, controller.signal);
      if (controller.signal.aborted) return;
      const status = result.response?.status;
      const answer = result.data;
      if (status === expected && answer && isSecurityId(answer.draftId)) {
        onDone(answer);
        return;
      }
      if (status === expected || status === undefined || status >= 500) setError(t('flow.importUncertain'));
      else if (status === 403) setError(t('flow.importDenied'));
      else setError(problemDetail(result.error) || t('flow.importFailed'));
    } catch {
      if (!controller.signal.aborted) setError(t('flow.importUncertain'));
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }

  return (
    <ConfirmPanel title={title} level={3} focusOnOpen>
      <p className="ui-section-hint">{hint}</p>
      <FileField
        label={t('flow.importFile')}
        accept=".zip,application/zip"
        disabled={busy}
        onChange={(event) => {
          setFile(event.target.files?.[0] ?? null);
          setError(null);
        }}
      />
      {tooLarge && <Notice tone="error">{t('flow.importTooLarge')}</Notice>}
      {error && <Notice tone="error">{error}</Notice>}
      <FormActions>
        <ActionButton label={t('flow.importCancel')} disabled={busy} onClick={onCancel} />
        <ActionButton
          variant="primary"
          label={busy ? working : submit}
          busy={busy}
          disabled={busy || !file || file.size === 0 || tooLarge}
          onClick={() => void upload()}
        />
      </FormActions>
    </ConfirmPanel>
  );
}

/**
 * Imports a module project (.zip) as a new draft of the author's own. An import never changes an existing draft; the
 * server checks the project against the adapter installed here and saves it the way a draft saved in the app is saved.
 * A code project is built by the server first, so one that does not build is refused with the compiler's errors.
 */
export function ModuleProjectImport({
  onImported,
  onCancel,
}: {
  onImported: (imported: ModuleProjectImportResponse) => void;
  onCancel: () => void;
}) {
  return (
    <ProjectUpload
      title={t('flow.importTitle')}
      hint={t('flow.importHint')}
      submit={t('flow.importSubmit')}
      working={t('flow.importWorking')}
      expected={201}
      send={(file, signal) => importGuidedModuleProject({ body: file, credentials: 'same-origin', signal })}
      onDone={onImported}
      onCancel={onCancel}
    />
  );
}

/**
 * Updates a code draft from a newer copy of its project: the next revision, built by the server before it is saved.
 * The project must be the same module at the same version, and the draft must be at the revision the author is looking
 * at and out of review; the server says which when it refuses.
 */
export function ModuleProjectUpdate({
  draftId,
  revision,
  name,
  onUpdated,
  onCancel,
}: {
  draftId: string;
  revision: number;
  name: string;
  onUpdated: (updated: ModuleProjectImportResponse) => void;
  onCancel: () => void;
}) {
  return (
    <ProjectUpload
      title={t('flow.codeUpdateTitle', { name })}
      hint={t('flow.codeUpdateHint')}
      submit={t('flow.codeUpdateSubmit')}
      working={t('flow.codeUpdateWorking')}
      expected={200}
      send={(file, signal) =>
        updateGuidedModuleCodeProject({
          path: { id: draftId },
          query: { expectedRevision: revision },
          body: file,
          credentials: 'same-origin',
          signal,
        })
      }
      onDone={onUpdated}
      onCancel={onCancel}
    />
  );
}

/** What an import brought in: a link to the new draft, and anything the author should know before testing it. */
export function ModuleProjectImported({
  imported,
  onDismiss,
}: {
  imported: ModuleProjectImportResponse;
  onDismiss: () => void;
}) {
  const ignored = imported.ignoredFiles ?? [];
  const unserved = imported.unservedInputs ?? [];
  const name = imported.displayName || t('flow.untitled');
  return (
    <Notice tone={unserved.length > 0 ? 'warning' : 'success'} onDismiss={onDismiss}>
      <p>{t('flow.imported', { name })}</p>
      <ContextLink
        href={hashFor('authoring', `draft:${imported.draftId ?? ''}`)}
        label={t('flow.importOpen', { name })}
      />
      {unserved.length > 0 && (
        <>
          <p>{t('flow.importUnserved')}</p>
          <ul>
            {unserved.map((input) => (
              <li key={input.inputId}>
                {t('flow.importUnservedInput', { input: input.inputId ?? '', reason: input.explanation ?? '' })}
              </li>
            ))}
          </ul>
        </>
      )}
      {ignored.length > 0 && <p>{t('flow.importIgnored', { files: ignored.join(', ') })}</p>}
    </Notice>
  );
}
