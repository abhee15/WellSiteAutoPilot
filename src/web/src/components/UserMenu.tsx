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

  // Display only: role names never decide what the person may do.
  const roleNames = Array.isArray(user?.roleNames) ? user.roleNames : [];

  const themeChoice = useThemeChoice();
  const forcedColors = useForcedColors();
  const themeNames: Record<ThemeChoice, string> = {
    light: t('theme.light'),
    dark: t('theme.dark'),
    contrast: t('theme.contrast'),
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
        {/* Who is signed in and in which role. Only what the person can act on or would want to check:
            the panel only opens while they are signed in, and the server decides access on every action. */}
        {!user ? (
          <p role="status">{t('session.noDetails')}</p>
        ) : (
          <div className="user-panel-head">
            <strong>{displayName}</strong>
            {user.identityName !== displayName && <span>{user.identityName}</span>}
            {roleNames.length > 0 && <span>{roleNames.join(', ')}</span>}
          </div>
        )}
        <RadioGroup
          label={t('theme.label')}
          helper={forcedColors ? t('theme.forcedColors') : undefined}
          value={themeChoice}
          options={themeChoices.map((value) => ({ value, label: themeNames[value] }))}
          onChange={(value) => chooseTheme(value as ThemeChoice)}
        />
        {hasPermission(user, 'security.manage') && (
          <ContextLink href="#access" label={t('access.menu')} className="user-panel-link" />
        )}
      </div>
    </details>
  );
}
