import type { GuidedModuleCodeFileResponse } from '../api/generated/v1';
import { CollapsibleSection } from '../components/Section';
import { CodeBlock } from '../components/CodeBlock';
import { t } from '../localization';
import './authoringCode.css';

/**
 * The source of a code module, as the author's draft holds it or as a reviewer reads it from the submitted package: one
 * file to a section, read only, because code is changed offline and imported again.
 */
export function AuthoringCodeFiles({ files }: { files: readonly GuidedModuleCodeFileResponse[] }) {
  return (
    <section className="authoring-code-files" aria-label={t('flow.codeFiles')}>
      <h3>{t('flow.codeFilesCount', { count: String(files.length) })}</h3>
      {files.map((file) => (
        <CollapsibleSection key={file.path} title={file.path} quiet>
          <CodeBlock label={t('flow.codeFile', { path: file.path ?? '' })}>{file.text}</CodeBlock>
        </CollapsibleSection>
      ))}
    </section>
  );
}

/** What a code draft is written in, for the module list and the draft's page; null for a draft built in the app. */
export function codeKindLabel(runtime: string | null | undefined): string | null {
  if (runtime === 'DotNet') return t('flow.codeKindDotNet');
  if (runtime === 'Python') return t('flow.codeKindPython');
  return null;
}
