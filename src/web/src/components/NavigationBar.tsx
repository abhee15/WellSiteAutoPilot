import type { Ref } from 'react';
import { Menu } from 'lucide-react';
import { t } from '../localization';
import { ActionButton } from './ActionButton';

/** The bar at the top of a phone screen: the labelled way into the navigation drawer. */
export function NavigationBar({
  buttonRef,
  open,
  controls,
  onShow,
}: {
  buttonRef: Ref<HTMLButtonElement>;
  open: boolean;
  controls: string;
  onShow: () => void;
}) {
  return (
    <header className="nav-bar" inert={open}>
      <ActionButton
        ref={buttonRef}
        icon={Menu}
        label={t('nav.menu')}
        aria-expanded={open}
        aria-controls={controls}
        onClick={onShow}
      />
      <strong>WellSite AutoPilot</strong>
    </header>
  );
}
