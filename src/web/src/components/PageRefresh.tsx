import { createContext, useContext } from 'react';
import { createPortal } from 'react-dom';
import { RefreshCw } from 'lucide-react';
import { t } from '../localization';
import { formatClock } from '../format';
import { ActionButton } from './ActionButton';

/** The page header's slot for the "Updated" time and Refresh, when a page owns its own data. */
export const PageHeaderSlot = createContext<HTMLElement | null>(null);

/**
 * "Updated" and Refresh for the whole page. Every page shows them in the same place: the header. Rendered without a
 * header (a page on its own), they stay where the page put them. A button that reloads one panel is not this.
 */
export function PageRefresh({
  label,
  onRefresh,
  updatedAt,
  busy,
  disabled,
}: {
  label: string;
  onRefresh?: () => void;
  updatedAt?: Date | null;
  busy?: boolean;
  disabled?: boolean;
}) {
  const slot = useContext(PageHeaderSlot);
  const content = (
    <>
      {updatedAt && (
        <span className="last-updated">
          {t('page.updated')} {formatClock(updatedAt)}
        </span>
      )}
      {onRefresh && (
        <ActionButton icon={RefreshCw} iconOnly label={label} busy={busy} disabled={disabled} onClick={onRefresh} />
      )}
    </>
  );
  return slot ? createPortal(content, slot) : <div className="page-refresh">{content}</div>;
}
