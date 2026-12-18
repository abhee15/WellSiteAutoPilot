import { downloadGuidedModuleProject } from '../api/generated/v1';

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

/**
 * Downloads one of the author's drafts as a module project: the draft's manifest, rules and scenarios, the project file
 * naming its adapter, and that adapter's stub, for continuing the module offline. Resolves false when nothing was saved.
 */
export async function downloadModuleProject(draftId: string, signal?: AbortSignal): Promise<boolean> {
  const result = await downloadGuidedModuleProject({
    path: { id: draftId },
    credentials: 'same-origin',
    parseAs: 'blob',
    signal,
  });
  const content: unknown = result.data;
  if (result.response?.status !== 200 || !(content instanceof Blob) || content.size === 0) return false;
  save(content, projectFileName(result.response.headers.get('content-disposition'), 'module-project.zip'));
  return true;
}
