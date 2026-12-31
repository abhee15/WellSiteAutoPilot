import type { ReactNode } from 'react';
import './codeBlock.css';

/**
 * Preformatted technical text (JSON, schemas, raw output, code files). It can scroll sideways, and a scrolling area that
 * cannot take focus is unreachable by keyboard, so it is focusable and named. Its look has one owner, codeBlock.css:
 * it takes no class from the page, so a page cannot give one block a frame or a gutter the others lack.
 */
export function CodeBlock({ label, children }: { label: string; children: ReactNode }) {
  return (
    <pre className="code-block" role="region" aria-label={label} tabIndex={0}>
      {children}
    </pre>
  );
}
