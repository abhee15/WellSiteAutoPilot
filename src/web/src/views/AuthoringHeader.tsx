import type { ReactNode } from 'react';
import { ArrowLeft } from 'lucide-react';
import { ActionLink } from '../components/ActionButton';
import { StatusIndicator } from '../components/Status';
import type { StatusTone } from '../components/Status';
import { t } from '../localization';
import { moduleVersionLabel } from '../components/moduleNames';
import { hashFor } from '../routing';
import './authoringHeader.css';

/** Where a module stands in review, as its header shows it. */
export type AuthoringStage = 'draft' | 'inReview' | 'changesRequested' | 'approved';

const STAGES: Record<AuthoringStage, { tone: StatusTone; label: () => string }> = {
  draft: { tone: 'warning', label: () => t('flow.stageDraft') },
  inReview: { tone: 'info', label: () => t('flow.stageReview') },
  changesRequested: { tone: 'warning', label: () => t('flow.stageChangesRequested') },
  approved: { tone: 'success', label: () => t('flow.stageApproved') },
};

/**
 * The one header of a module being authored, for drafts built in the app and code drafts alike (docs/design/
 * ui-conventions.md, "Module authoring header"). One row: the way back, the module's name, what it is (provider, the
 * language of a code module, version) and where it stands, then its actions on the right, level with the name. Under it,
 * one quiet line only when there is something to say: `titleNote` is the name field's own message (a name already taken)
 * and always shows; `note` says something about the module (where it came from, what its state means) and is left out
 * when the header is narrow; `actionNote` says something about the actions (why one is
 * unavailable, that a save went through) and always shows, because a greyed-out button needs its reason. An outcome or
 * a request that must be read (an error, a reviewer's requested changes) goes in `children`, under the header.
 */
export function AuthoringHeader({
  title,
  provider,
  kind,
  version,
  stage,
  actions,
  titleNote,
  note,
  actionNote,
  children,
}: {
  /** The name: a heading when it cannot change, otherwise the name field with its label hidden. */
  title: ReactNode;
  /** The provider's own name, from useProviderName; empty while it is not known yet, so no key shows in its place. */
  provider: string;
  /** What a code module is written in; left out for a module built in the app. */
  kind?: string;
  version?: string;
  stage: AuthoringStage;
  actions: ReactNode;
  /** The name field's message, with the id the field names in aria-describedby. */
  titleNote?: ReactNode;
  note?: ReactNode;
  actionNote?: ReactNode;
  children?: ReactNode;
}) {
  const { tone, label } = STAGES[stage];
  return (
    <header className="authoring-header">
      <div className="authoring-header-row">
        <div className="authoring-header-identity">
          <ActionLink
            href={hashFor('authoring')}
            label={t('flow.allModules')}
            icon={ArrowLeft}
            iconOnly
            variant="quiet"
          />
          <div className="authoring-header-title">{title}</div>
          <div className="authoring-header-facts">
            {provider && (
              <span className="authoring-provider-tag">
                <span className="visually-hidden">{t('flow.provider')}: </span>
                {provider}
              </span>
            )}
            {kind && <span className="authoring-header-fact">{kind}</span>}
            {version && <span className="authoring-header-fact">{moduleVersionLabel(version)}</span>}
            {/* Announced, so submitting, withdrawing or approving is heard as the status changes. */}
            <StatusIndicator tone={tone} label={label()} announce />
          </div>
        </div>
        <div className="authoring-header-actions">{actions}</div>
      </div>
      {(titleNote || note || actionNote) && (
        <div className="authoring-header-notes">
          {(titleNote || note) && (
            <div className="authoring-header-about">
              {titleNote}
              {note && <div className="authoring-header-note">{note}</div>}
            </div>
          )}
          {actionNote && <div className="authoring-header-action-note">{actionNote}</div>}
        </div>
      )}
      {children}
    </header>
  );
}
