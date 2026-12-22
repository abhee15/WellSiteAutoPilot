import { downloadGuidedModuleProject } from '../api/generated/v1';

/** The server's explanation of a refusal (a problem's detail), or an empty string when it gave none. */
export const problemDetail = (error: unknown): string =>
  typeof error === 'object' && error !== null && typeof (error as { detail?: unknown }).detail === 'string'
    ? (error as { detail: string }).detail
    : '';

/** The largest project the server imports, the same as a module package upload. */
export const MAXIMUM_PROJECT_BYTES = 16 * 1024 * 1024;

/**
 * The file name the server gave the download ("module-id-1.0.0.zip"), or the fallback when the header is missing.
 * The server keeps the name to safe characters; anything that could leave the download folder is still dropped here.
 */
export function projectFileName(disposition: string | null | undefined, fallback: string): string {
  const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition ?? '');
  let name = fallback;
  if (match?.[1]) {
    try {
      name = decodeURIComponent(match[1]);
    } catch {
      name = match[1];
    }
  }
  const safe = name.replace(/[^A-Za-z0-9._-]/g, '_').replace(/^[._-]+/, '');
  return safe.toLowerCase().endsWith('.zip') && safe.length > 4 ? safe : fallback;
}

/** Saves bytes the browser holds as a file, the way a download link would. */
function save(content: Blob, fileName: string) {
  const url = URL.createObjectURL(content);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.rel = 'noopener';
  document.body.append(link);
  link.click();
  link.remove();
  // The click has started the download; the URL is released after the browser has read it.
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** What a draft downloads as: its rules, which import back as a draft, or .NET or Python code written from the rules. */
export type ProjectFormat = 'rules' | 'dotnet' | 'python';

/** A download that saved a file, or one that did not, with the server's reason when it gave one. */
export type ProjectDownload = { saved: true } | { saved: false; problem?: string };

/**
 * Downloads one of the author's drafts as a module project, for continuing the module offline: its manifest, the project
 * file naming its adapter and that adapter's stub, with the rules and scenarios or with C# or Python written from the rules.
 * A code project needs rules that pass the checks a submitted draft passes; when they do not, the server's reason comes back.
 */
export async function downloadModuleProject(
  draftId: string,
  format: ProjectFormat = 'rules',
  signal?: AbortSignal,
): Promise<ProjectDownload> {
  const result = await downloadGuidedModuleProject({
    path: { id: draftId },
    query: format === 'rules' ? undefined : { format },
    credentials: 'same-origin',
    parseAs: 'blob',
    signal,
  });
  const content: unknown = result.data;
  if (result.response?.status !== 200 || !(content instanceof Blob) || content.size === 0) {
    const error: unknown = result.error;
    const detail =
      result.response?.status === 400 && typeof error === 'object' && error !== null && 'detail' in error
        ? error.detail
        : undefined;
    return typeof detail === 'string' && detail.trim() !== '' ? { saved: false, problem: detail } : { saved: false };
  }
  save(content, projectFileName(result.response.headers.get('content-disposition'), 'module-project.zip'));
  return { saved: true };
}
