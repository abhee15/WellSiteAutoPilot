import { lazy } from 'react';
import type { ComponentType } from 'react';

/** A section's code could not be fetched: the server was unreachable, or an upgrade replaced the files. */
export class SectionLoadError extends Error {
  override name = 'SectionLoadError';
}

/**
 * `lazy()` for a named section. React remembers a failed load, so rendering again cannot recover; the page boundary
 * recognises this error and offers a reload instead of a retry.
 */
// eslint-disable-next-line @typescript-eslint/no-explicit-any -- the constraint `lazy` itself declares
export function lazySection<T extends ComponentType<any>>(load: () => Promise<T>) {
  return lazy(() =>
    load().then(
      (component) => ({ default: component }),
      (reason: unknown) => {
        throw new SectionLoadError(reason instanceof Error ? reason.message : String(reason));
      },
    ),
  );
}
