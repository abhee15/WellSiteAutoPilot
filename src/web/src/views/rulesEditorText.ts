import { t } from '../localization';
import { emptyRules, parseRules } from './rulesModel';
import type { RulesModel } from './rulesModel';

/** The rules as the editor shows them: the saved definition, formatted. */
export function editorText(model: RulesModel): string {
  return JSON.stringify(model, null, 2) + '\n';
}

export type EditorRead = { model: RulesModel; problem: null } | { model: null; problem: string };

type Json = unknown;

/** The first place where the text says something the rules model does not hold, or null when the model holds it all. */
function firstUncovered(raw: Json, held: Json, path: string): string | null {
  if (Array.isArray(raw)) {
    if (!Array.isArray(held)) return path;
    for (let index = 0; index < raw.length; index++) {
      const found = firstUncovered(raw[index], held[index], `${path}[${index}]`);
      if (found !== null) return found;
    }
    return null;
  }
  if (typeof raw === 'object' && raw !== null) {
    if (typeof held !== 'object' || held === null || Array.isArray(held)) return path;
    for (const [key, value] of Object.entries(raw)) {
      const here = path === '' ? key : `${path}.${key}`;
      if (!(key in held)) return here;
      const found = firstUncovered(value, (held as Record<string, Json>)[key], here);
      if (found !== null) return found;
    }
    return null;
  }
  return raw === held ? null : path;
}

/**
 * Reads editor text back into the rules model. Anything the model could not hold (an unknown member, a value of the
 * wrong kind) is refused with its location rather than silently dropped, so switching views never loses text.
 */
export function readEditorText(text: string): EditorRead {
  let raw: Json;
  try {
    raw = text.trim() === '' ? emptyRules : JSON.parse(text);
  } catch (error) {
    return { model: null, problem: t('flow.editorInvalidJson', { detail: (error as Error).message }) };
  }
  const model = parseRules(JSON.stringify(raw));
  const uncovered = model ? firstUncovered(raw, model, '') : '';
  if (!model || uncovered !== null) {
    return { model: null, problem: t('flow.editorNotRules', { path: uncovered || t('flow.editorWholeText') }) };
  }
  return { model, problem: null };
}
