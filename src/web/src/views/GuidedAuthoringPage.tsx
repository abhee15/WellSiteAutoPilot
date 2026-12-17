import { useEffect, useState } from 'react';
import {
  approveGuidedModuleSubmission,
  getGuidedModuleSubmission,
  requestGuidedModuleSubmissionChanges,
} from '../api/generated/v1/sdk.gen';
import type { GuidedModuleReviewResponse, GuidedPressureReadingRequest } from '../api/generated/v1/types.gen';
import { ActionButton } from '../components/ActionButton';
import { ContextLink } from '../components/ContextLink';
import { PageTabNav } from '../components/PageTabNav';
import { GuidedReviewQueue } from './GuidedReviewQueue';
import { AuthoringFlow } from './AuthoringFlow';
import { AuthoringModules } from './AuthoringModules';
import { AuthoringStarterKits } from './AuthoringSamples';
import { RulesReview } from './AuthoringReview';
import { TextAreaField, TextField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { PanelHeader } from '../components/common';
import { t } from '../localization';
import { hashFor, useHashDetail } from '../routing';
import { outcomeLabel } from '../words';
import './guidedAuthoring.css';

const pressureEntryPoint = 'wsa.declarative.difference.v1';

function isPressure(manifestJson: string | null | undefined) {
  return manifestJson && (JSON.parse(manifestJson) as { entryPoint?: string }).entryPoint === pressureEntryPoint;
}

function PressureEvidence({
  reading,
  differential,
}: {
  reading: GuidedPressureReadingRequest;
  differential?: number | null;
}) {
  return (
    <>
      {t('guided.casing')} {reading.casingPsi == null ? t('guided.unavailable') : reading.casingPsi + ' psi'}
      {' · '}
      {t('guided.tubing')} {reading.tubingPsi == null ? t('guided.unavailable') : reading.tubingPsi + ' psi'}
      {differential != null && (
        <>
          {' '}
          {' · '}
          {t('guided.difference')} {differential} psi
        </>
      )}
    </>
  );
}

function displayName(manifestJson: string | null | undefined): string {
  return manifestJson ? (JSON.parse(manifestJson) as { displayName: string }).displayName : '';
}

async function loadReview(reference: string, signal?: AbortSignal) {
  const [id, revision, extra] = reference.trim().split('/');
  if (!id || !revision || extra !== undefined || !Number.isSafeInteger(Number(revision)) || Number(revision) < 1)
    throw new Error();
  const { data } = await getGuidedModuleSubmission({ path: { id, revision: Number(revision) }, signal });
  if (!data) throw new Error();
  return data;
}

export function ModuleAuthoringWorkspace({
  permissions,
  onRefresh,
}: {
  permissions: readonly string[];
  onRefresh: () => Promise<void>;
}) {
  const [detail] = useHashDetail('authoring');
  const canAuthor = permissions.includes('logic.authoring.manage');
  const canReview = permissions.includes('logic.authoring.review');
  const showStarterKits = canAuthor && detail === 'starter-kits';
  const showReviews = canReview && !showStarterKits && (!canAuthor || (Boolean(detail) && detail !== 'starter-kits'));
  const reviewReference = showReviews && detail !== 'reviews' && detail !== 'starter-kits' ? (detail ?? '') : '';
  if (canAuthor && (detail === 'new' || detail?.startsWith('new:')))
    return <AuthoringFlow key={detail} initialProvider={detail.slice('new:'.length)} canReview={canReview} />;
  if (canAuthor && detail?.startsWith('draft:'))
    return <AuthoringFlow key={detail} draftId={detail.slice('draft:'.length)} canReview={canReview} />;
  return (
    <>
      {canAuthor && (
        <PageTabNav
          label={t('guided.workspaceTabs')}
          activeId={showReviews ? 'reviews' : showStarterKits ? 'starterKits' : 'drafts'}
          tabs={[
            { id: 'drafts', label: t('guided.draftsTab'), href: hashFor('authoring') },
            ...(canReview
              ? [{ id: 'reviews', label: t('guided.reviewsTab'), href: hashFor('authoring', 'reviews') }]
              : []),
            {
              id: 'starterKits',
              label: t('guided.starterKitsTab'),
              href: hashFor('authoring', 'starter-kits'),
            },
          ]}
        />
      )}
      {canAuthor && !showReviews && !showStarterKits && <AuthoringModules />}
      {showStarterKits && <AuthoringStarterKits />}
      {showReviews && (
        <ModuleReview
          key={reviewReference || 'reviews'}
          initialReviewReference={reviewReference}
          canApprove={permissions.includes('logic.manage')}
          onRefresh={onRefresh}
        />
      )}
    </>
  );
}

export function ModuleReview({
  canApprove,
  initialReviewReference = '',
  onRefresh,
}: {
  canApprove: boolean;
  initialReviewReference?: string;
  onRefresh: () => Promise<void>;
}) {
  const showReviewQueue = !initialReviewReference;
  const [reviewKey, setReviewKey] = useState(initialReviewReference);
  const [review, setReview] = useState<GuidedModuleReviewResponse | null>(null);
  const [approvalReason, setApprovalReason] = useState('');
  const [changeReason, setChangeReason] = useState('');
  const [approved, setApproved] = useState(false);
  const [changesRequested, setChangesRequested] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);

  useEffect(() => {
    if (!initialReviewReference) return;
    const controller = new AbortController();
    setBusy(true);
    void loadReview(initialReviewReference, controller.signal)
      .then((data) => {
        if (!controller.signal.aborted) setReview(data);
      })
      .catch(() => {
        if (!controller.signal.aborted) setError(true);
      })
      .finally(() => {
        if (!controller.signal.aborted) setBusy(false);
      });
    return () => controller.abort();
  }, [initialReviewReference]);

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError(false);
    setApproved(false);
    setChangesRequested(false);
    try {
      await action();
    } catch {
      setError(true);
    } finally {
      setBusy(false);
    }
  }

  // A refused decision usually means the revision changed state elsewhere (the author withdrew it, or another
  // reviewer decided), so show where it stands now instead of leaving actions that can no longer succeed.
  async function decide(action: () => Promise<void>) {
    await run(async () => {
      try {
        await action();
      } catch (failure) {
        if (review?.draftId && review.revision)
          setReview(await loadReview(`${review.draftId}/${review.revision}`).catch(() => review));
        throw failure;
      }
    });
  }

  async function openReview() {
    setReview(null);
    setReview(await loadReview(reviewKey));
    setApprovalReason('');
    setChangeReason('');
  }

  async function approve() {
    if (!review?.draftId || !review.revision || !review.packageSha256) return;
    const { data } = await approveGuidedModuleSubmission({
      path: { id: review.draftId, revision: review.revision },
      body: { packageSha256: review.packageSha256, reason: approvalReason.trim() },
    });
    if (!data?.isEnabled) throw new Error();
    setApproved(true);
    await onRefresh();
  }

  async function requestChanges() {
    if (!review?.draftId || !review.revision) return;
    const { data } = await requestGuidedModuleSubmissionChanges({
      path: { id: review.draftId, revision: review.revision },
      body: { reason: changeReason.trim() },
    });
    if (!data || data.status !== 'ChangesRequested') throw new Error();
    setChangesRequested(true);
    setReview({
      ...review,
      status: data.status,
      decidedAtUtc: data.decidedAtUtc,
      decisionBy: data.decisionBy,
      reason: data.reason,
    });
    await onRefresh();
  }

  return (
    <section className="panel guided-authoring">
      <PanelHeader title={showReviewQueue ? t('guided.pendingReviews') : t('guided.reviewsTab')} />
      {error && <Notice tone="error">{t('guided.error')}</Notice>}
      {approved && <Notice tone="success">{t('guided.approved')}</Notice>}
      {changesRequested && <Notice tone="success">{t('guided.changesRequested')}</Notice>}
      <section className="guided-authoring-review" aria-label={t('guided.review')}>
        {showReviewQueue ? (
          <GuidedReviewQueue />
        ) : (
          <>
            <ContextLink href={hashFor('authoring', 'reviews')} label={t('guided.backToReviews')} />
            <TextField
              label={t('guided.reviewReference')}
              value={reviewKey}
              disabled={busy}
              onChange={(event) => {
                setReviewKey(event.target.value);
                setReview(null);
              }}
            />
            <ActionButton
              label={t('guided.review')}
              disabled={busy || !reviewKey.trim()}
              onClick={() => void run(openReview)}
            />
          </>
        )}
        {review && (
          <>
            {review.reviewedManifestJson && <h3>{displayName(review.reviewedManifestJson)}</h3>}
            {review.rulesJson ? (
              <RulesReview
                rulesJson={review.rulesJson}
                evidenceJson={review.rulesEvidenceJson}
                manifestJson={review.reviewedManifestJson}
              />
            ) : (
              <>
                <p>
                  {isPressure(review.reviewedManifestJson)
                    ? t('guided.pressureThreshold') + ' ' + review.definition?.default + ' psi'
                    : t('guided.threshold') + ' ' + review.definition?.default + '%'}
                </p>
                <p>{review.definition?.title}</p>
                <ul>
                  {review.cases?.map((item, index) => (
                    <li key={index}>
                      {item.pressure ? (
                        <PressureEvidence reading={item.pressure} differential={item.differentialPsi} />
                      ) : item.value == null ? (
                        t('guided.unavailable')
                      ) : (
                        item.value + '%'
                      )}{' '}
                      {' · '}
                      <span title={item.outcomeCode ?? item.failureCode ?? undefined}>
                        {outcomeLabel(item.outcomeCode ?? item.failureCode).text}
                      </span>
                    </li>
                  ))}
                </ul>
              </>
            )}
            {(review.status ?? 'InReview') === 'InReview' && (
              <div className="guided-authoring-approval">
                <TextAreaField
                  label={t('guided.changeReason')}
                  value={changeReason}
                  rows={3}
                  maxLength={2000}
                  required
                  disabled={busy}
                  onChange={(event) => setChangeReason(event.target.value)}
                />
                <ActionButton
                  label={t('guided.requestChanges')}
                  disabled={busy || !changeReason.trim() || approved || changesRequested}
                  onClick={() => void decide(requestChanges)}
                />
                {canApprove && (
                  <TextAreaField
                    label={t('guided.reason')}
                    value={approvalReason}
                    rows={2}
                    maxLength={500}
                    disabled={busy}
                    onChange={(event) => setApprovalReason(event.target.value)}
                  />
                )}
                {canApprove && (
                  <ActionButton
                    label={t('guided.approve')}
                    disabled={busy || !approvalReason.trim() || approved || changesRequested}
                    onClick={() => void decide(approve)}
                  />
                )}
              </div>
            )}
            {(review.status ?? 'InReview') === 'ChangesRequested' && review.reason && (
              <Notice tone="info">{t('guided.changesRequestedDetail', { reason: review.reason })}</Notice>
            )}
            {review.status === 'Withdrawn' && <Notice tone="info">{t('guided.withdrawnDetail')}</Notice>}
          </>
        )}
      </section>
    </section>
  );
}
