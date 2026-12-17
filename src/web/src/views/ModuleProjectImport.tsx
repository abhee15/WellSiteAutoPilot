import { useEffect, useRef, useState } from 'react';
import { importGuidedModuleProject } from '../api/generated/v1';
import type { ModuleProjectImportResponse } from '../api/generated/v1';
import { ActionButton } from '../components/ActionButton';
import { ContextLink } from '../components/ContextLink';
import { ConfirmPanel, FileField, FormActions } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { t } from '../localization';
import { hashFor } from '../routing';
import { isSecurityId } from '../security/identifiers';
import { MAXIMUM_PROJECT_BYTES } from './moduleProjectTransfer';

const detailOf = (error: unknown) =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : '';

/**
 * Imports a module project (.zip) as a new draft of the author's own. An import never changes an existing draft; the
 * server checks the project against the adapter installed here and saves it the way a draft saved in the app is saved,
 * so a project it refuses explains why in the problem's detail.
 */
export function ModuleProjectImport({
  onImported,
  onCancel,
}: {
  onImported: (imported: ModuleProjectImportResponse) => void;
  onCancel: () => void;
}) {
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const pending = useRef(false);
  const request = useRef<AbortController | null>(null);
  useEffect(() => () => request.current?.abort(), []);
  const tooLarge = !!file && file.size > MAXIMUM_PROJECT_BYTES;

  async function submit() {
    if (!file || file.size === 0 || tooLarge || pending.current) return;
    pending.current = true;
    setBusy(true);
    setError(null);
    const controller = new AbortController();
    request.current = controller;
    try {
      const result = await importGuidedModuleProject({
        body: file,
        credentials: 'same-origin',
        signal: controller.signal,
      });
      if (controller.signal.aborted) return;
      const status = result.response?.status;
      const imported = result.data;
      if (status === 201 && imported && isSecurityId(imported.draftId)) {
        onImported(imported);
        return;
      }
      if (status === 201 || status === undefined || status >= 500) setError(t('flow.importUncertain'));
      else if (status === 403) setError(t('flow.importDenied'));
      else setError(detailOf(result.error) || t('flow.importFailed'));
    } catch {
      if (!controller.signal.aborted) setError(t('flow.importUncertain'));
    } finally {
      pending.current = false;
      setBusy(false);
    }
  }

  return (
    <ConfirmPanel title={t('flow.importTitle')} level={3} focusOnOpen>
      <p className="ui-section-hint">{t('flow.importHint')}</p>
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
          label={t(busy ? 'flow.importWorking' : 'flow.importSubmit')}
          busy={busy}
          disabled={busy || !file || file.size === 0 || tooLarge}
          onClick={() => void submit()}
        />
      </FormActions>
    </ConfirmPanel>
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
