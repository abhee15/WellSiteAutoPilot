import { ContextLink } from './ContextLink';
import { useEffect, useRef } from 'react';
import { hasPermission } from '../security/sessionAccess';
import type { CurrentUserResponse } from '../api/generated/v1/types.gen';
import { t } from '../localization';
import { ChevronMark } from './Chevron';
import { RadioGroup } from './FormFields';
import { chooseTheme, themeChoices, useForcedColors, useThemeChoice } from '../theme';
import type { ThemeChoice } from '../theme';

export function UserMenu({
  user,
  isLoading,
}: {
  user: CurrentUserResponse | null;
  isLoading: boolean;
}) {
  const displayName = user?.displayName?.trim() || user?.identityName ||
    (isLoading ? t('session.loading') : t('session.unavailable'));

  const themeChoice = useThemeChoice();
  const forcedColors = useForcedColors();
  const themeNames: Record<ThemeChoice, string> = {
    light: t('theme.light'),
    dark: t('theme.dark'),
    contrast: t('theme.contrast'),
    system: t('theme.system'),
  };
  const menu = useRef<HTMLDetailsElement>(null);
  // Standard disclosure behaviour: Escape closes and returns focus to the button, and so does
  // clicking anywhere outside the menu.
  useEffect(() => {
    const close = (event: Event) => {
      const element = menu.current;
      if (!element?.open) return;
      if (event instanceof KeyboardEvent) {
        if (event.key !== 'Escape') return;
        element.open = false;
        element.querySelector('summary')?.focus();
      } else if (!element.contains(event.target as Node)) {
        element.open = false;
      }
    };
    document.addEventListener('keydown', close);
    document.addEventListener('pointerdown', close);
    return () => {
      document.removeEventListener('keydown', close);
      document.removeEventListener('pointerdown', close);
    };
  }, []);

  return (
    <details className="user-menu" ref={menu}>
      <summary aria-label={t('session.label', { name: displayName })}>
        {/* The initial is drawn by the style sheet: it is decoration, not part of the button's visible text. */}
        <span className="user-avatar" aria-hidden="true" data-initial={displayName.charAt(0).toUpperCase()} />
        <span className="user-label">{displayName}</span>
        <span className="user-menu-chevron" aria-hidden="true"><ChevronMark direction="up" /></span>
      </summary>
      <div className="user-panel">
        <strong>{t('session.heading')}</strong>
        {!user ? (
          <p role="status">{t('session.noDetails')}</p>
        ) : (
          <dl>
            <dt>{t('session.identity')}</dt>
            <dd>{user.identityName}</dd>
            <dt>{t('session.account')}</dt>
            <dd>{user.isActive ? t('session.active') : t('session.inactive')}</dd>
            <dt>{t('session.access')}</dt>
            <dd>{t('session.permissionCount', { count: user.permissions?.length ?? 0 })}</dd>
          </dl>
        )}
        <RadioGroup
          label={t('theme.label')}
          helper={t(forcedColors ? 'theme.forcedColors' : 'theme.help')}
          value={themeChoice}
          options={themeChoices.map((value) => ({ value, label: themeNames[value] }))}
          onChange={(value) => chooseTheme(value as ThemeChoice)}
        />
        <p className="user-panel-note">{t('session.authNotice')}</p>
        {hasPermission(user, 'security.manage') && (
          <ContextLink href="#access" label={t('access.menu')} className="user-panel-link" />
        )}
      </div>
    </details>
  );
}
