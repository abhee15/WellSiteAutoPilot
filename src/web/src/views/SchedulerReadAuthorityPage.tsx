import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ActionButton } from '../components/ActionButton';
import { PanelHeader } from '../components/common';
import { SelectField } from '../components/FormFields';
import { Notice } from '../components/Notice';
import { PanelLoading } from '../components/LoadingIndicator';
import { Status } from '../components/Status';
import { RefreshCw } from 'lucide-react';
import { t } from '../localization';
import './schedulerAuthority.css';
import { loadSecurityUsers } from './accessManagement';
import type { VerifiedSecurityUser } from './accessManagement';
import {
  loadSchedulerReadAuthority,
  saveSchedulerReadAuthority,
  SchedulerReadAuthorityError,
} from './schedulerReadAuthority';
import type {
  SchedulerReadAuthorityErrorKind,
  SchedulerReadAuthorityStatus,
  SchedulerReadAuthoritySource,
} from './schedulerReadAuthority';
import { useUnsavedChangesGuard } from '../navigationGuard';
import type { MessageKey } from '../localization';

const sourceLabels: Record<SchedulerReadAuthoritySource, MessageKey> = {
  Unset: 'schedulerAuthority.sourceUnset',
  Configuration: 'schedulerAuthority.sourceConfiguration',
  Database: 'schedulerAuthority.sourceDatabase',
};

function errorLabel(kind: SchedulerReadAuthorityErrorKind): string {
  switch (kind) {
    case 'accessDenied':
      return t('schedulerAuthority.denied');
    case 'invalid':
      return t('schedulerAuthority.invalid');
    case 'invalidResponse':
      return t('schedulerAuthority.invalidResponse');
    case 'unavailable':
      return t('schedulerAuthority.unavailable');
  }
}

/**
 * Administers the Scheduler read-authority deployment setting (ADR-010, P205): the one service principal, if
 * any, that scheduled runs act as when reading live provider data. A fresh install has nothing configured here,
 * so scheduled recommendations and autonomous actions cannot read live data until an administrator sets it.
 */
export function SchedulerReadAuthorityPage() {
  const [status, setStatus] = useState<SchedulerReadAuthorityStatus | null>(null);
  const [users, setUsers] = useState<VerifiedSecurityUser[]>([]);
  const [selectedUserId, setSelectedUserId] = useState('');
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<SchedulerReadAuthorityErrorKind | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const requestRef = useRef<AbortController | null>(null);
  const mutationRef = useRef<AbortController | null>(null);

  const reload = useCallback(async () => {
    requestRef.current?.abort();
    const abort = new AbortController();
    requestRef.current = abort;
    setLoading(true);
    setError(null);
    try {
      const [current, directory] = await Promise.all([
        loadSchedulerReadAuthority(abort.signal),
        loadSecurityUsers(abort.signal),
      ]);
      if (abort.signal.aborted) return;
      setStatus(current);
      // The current principal may have left the 100-user picker snapshot (inactive, renamed, or simply not in
      // the first page); carry it anyway so a configured identity is never silently hidden from the picker.
      setUsers(
        current.servicePrincipalUserId && !directory.some((item) => item.userId === current.servicePrincipalUserId)
          ? [
              ...directory,
              {
                userId: current.servicePrincipalUserId,
                identityName: current.servicePrincipalIdentityName ?? current.servicePrincipalUserId,
                isActive: current.servicePrincipalIsActive,
                activeDirectGrantCount: 0,
              } as VerifiedSecurityUser,
            ]
          : directory,
      );
      setSelectedUserId(current.servicePrincipalUserId ?? '');
    } catch (cause) {
      if (abort.signal.aborted) return;
      setStatus(null);
      setUsers([]);
      setError(cause instanceof SchedulerReadAuthorityError ? cause.kind : 'unavailable');
    } finally {
      if (requestRef.current === abort) {
        requestRef.current = null;
        setLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    void reload();
    return () => {
      requestRef.current?.abort();
      requestRef.current = null;
    };
  }, [reload]);

  const dirty = selectedUserId !== (status?.servicePrincipalUserId ?? '');
  const markSaved = useUnsavedChangesGuard(dirty);

  const save = async () => {
    if (!dirty || saving || mutationRef.current) return;
    const abort = new AbortController();
    mutationRef.current = abort;
    setSaving(true);
    setNotice(null);
    try {
      const updated = await saveSchedulerReadAuthority(selectedUserId || null, abort.signal);
      if (abort.signal.aborted) return;
      setStatus(updated);
      markSaved();
      setNotice(selectedUserId ? t('schedulerAuthority.saved') : t('schedulerAuthority.cleared'));
    } catch (cause) {
      if (abort.signal.aborted) return;
      setError(cause instanceof SchedulerReadAuthorityError ? cause.kind : 'unavailable');
    } finally {
      if (mutationRef.current === abort) {
        mutationRef.current = null;
        setSaving(false);
      }
    }
  };

  const sourceTone = useMemo(() => {
    if (!status) return undefined;
    return status.source === 'Database'
      ? status.servicePrincipalIsActive
        ? 'Active'
        : 'Failed'
      : status.source === 'Configuration'
        ? 'Pending'
        : 'Inactive';
  }, [status]);

  return (
    <section className="panel" aria-label={t('schedulerAuthority.heading')}>
      <PanelHeader
        title={t('schedulerAuthority.heading')}
        actions={
          <ActionButton
            icon={RefreshCw}
            iconOnly
            label={t('schedulerAuthority.refresh')}
            disabled={loading}
            onClick={() => void reload()}
          />
        }
      />
      <div className="scheduler-authority">
        <p className="access-note scheduler-authority-intro">{t('schedulerAuthority.intro')}</p>
        {error && <Notice tone="error">{errorLabel(error)}</Notice>}
        {notice && <Notice>{notice}</Notice>}
        {loading ? (
          <PanelLoading label={t('schedulerAuthority.loading')} />
        ) : (
          !error &&
          status && (
            <>
              <dl className="scheduler-authority-facts">
                <div>
                  <dt>{t('schedulerAuthority.currentModeLabel')}</dt>
                  <dd>
                    {status.mode === 'Gateway'
                      ? t('schedulerAuthority.modeGateway')
                      : t('schedulerAuthority.modeServicePrincipal')}
                  </dd>
                </div>
                <div>
                  <dt>{t('schedulerAuthority.currentSourceLabel')}</dt>
                  <dd>
                    <Status value={sourceTone} label={t(sourceLabels[status.source])} />
                  </dd>
                </div>
                <div>
                  <dt>{t('schedulerAuthority.currentPrincipalLabel')}</dt>
                  <dd>{status.servicePrincipalIdentityName ?? t('schedulerAuthority.none')}</dd>
                </div>
              </dl>
              {status.mode === 'Gateway' && <Notice>{t('schedulerAuthority.modeGatewayNote')}</Notice>}
              {status.servicePrincipalUserId && !status.servicePrincipalIsActive && (
                <Notice tone="warning">{t('schedulerAuthority.principalInactive')}</Notice>
              )}
              {status.mode === 'ServicePrincipal' && status.source === 'Unset' && (
                <Notice tone="warning">{t('schedulerAuthority.unsetWarning')}</Notice>
              )}
              <div className="scheduler-authority-change">
                <h3 className="scheduler-authority-heading">{t('schedulerAuthority.changeHeading')}</h3>
                <SelectField
                  label={t('schedulerAuthority.chooseUser')}
                  value={selectedUserId}
                  disabled={saving}
                  onChange={(event) => setSelectedUserId(event.target.value)}
                >
                  <option value="">{t('schedulerAuthority.none')}</option>
                  {users
                    .filter((user) => user.isActive || user.userId === selectedUserId)
                    .sort((a, b) => a.identityName.localeCompare(b.identityName))
                    .map((user) => (
                      <option key={user.userId} value={user.userId}>
                        {user.identityName}
                        {!user.isActive ? ' ' + t('schedulerAuthority.inactiveSuffix') : ''}
                      </option>
                    ))}
                </SelectField>
                <div className="ui-form-actions">
                  <ActionButton
                    label={saving ? t('schedulerAuthority.saving') : t('schedulerAuthority.save')}
                    variant="primary"
                    disabled={!dirty || saving}
                    onClick={() => void save()}
                  />
                </div>
              </div>
            </>
          )
        )}
      </div>
    </section>
  );
}
