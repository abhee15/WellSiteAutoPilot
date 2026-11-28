import { jsonLanguage } from '@codemirror/lang-json';

export type JsonTree = ReturnType<typeof jsonLanguage.parser.parse>;
type JsonNode = JsonTree['topNode'];

export const parseJson = (text: string): JsonTree => jsonLanguage.parser.parse(text);

const valueNames = new Set(['Object', 'Array', 'String', 'Number', 'True', 'False', 'Null']);

function decode(raw: string): string {
  try {
    return JSON.parse(raw) as string;
  } catch {
    return raw;
  }
}

function valuesOf(node: JsonNode): JsonNode[] {
  const found: JsonNode[] = [];
  for (let child = node.firstChild; child; child = child.nextSibling) if (valueNames.has(child.name)) found.push(child);
  return found;
}

function propertyName(property: JsonNode, text: string): string | null {
  const name = property.firstChild;
  return name?.name === 'PropertyName' ? decode(text.slice(name.from, name.to)) : null;
}

function memberValue(object: JsonNode, key: string, text: string): JsonNode | null {
  for (let property = object.firstChild; property; property = property.nextSibling) {
    if (property.name !== 'Property' || propertyName(property, text) !== key) continue;
    return valuesOf(property)[0] ?? null;
  }
  return null;
}

/** `rules[2].recommend.valueExpression` as ['rules', 2, 'recommend', 'valueExpression']. */
function segmentsOf(path: string): (string | number)[] {
  return [...path.matchAll(/([^.[\]]+)|\[(\d+)\]/g)].map((part) =>
    part[2] !== undefined ? Number(part[2]) : part[1]!,
  );
}

/** Where `index` characters of a string's decoded value sit in its source text, past any escapes. */
function sourceOffset(source: string, index: number): number {
  let at = 0;
  for (let seen = 0; at < source.length && seen < index; seen++)
    at += source[at] === '\\' ? (source[at + 1] === 'u' ? 6 : 2) : 1;
  return Math.min(at, source.length);
}

export type TextRange = { from: number; to: number };

/**
 * The range in the editor text that a diagnostic points at. `start` and `end` are offsets inside the string at `path`.
 * When the path or range is unknown it falls back to the nearest place that does exist, ending at the first character
 * of the document.
 */
export function locate(
  tree: JsonTree,
  text: string,
  path: string,
  start: number | null,
  end: number | null,
): TextRange {
  const top = tree.topNode.firstChild;
  if (!top) return { from: 0, to: Math.min(1, text.length) };
  let node: JsonNode = top;
  for (const segment of segmentsOf(path)) {
    const next: JsonNode | null | undefined =
      typeof segment === 'number'
        ? node.name === 'Array'
          ? valuesOf(node)[segment]
          : undefined
        : node.name === 'Object'
          ? memberValue(node, segment, text)
          : undefined;
    if (!next) break;
    node = next;
  }
  if (node.name === 'Object' || node.name === 'Array')
    return { from: node.from, to: Math.min(node.from + 1, text.length) };
  if (node.name !== 'String' || start === null || end === null) return { from: node.from, to: node.to };
  const source = text.slice(node.from + 1, node.to - 1);
  const from = node.from + 1 + sourceOffset(source, start);
  const to = node.from + 1 + sourceOffset(source, end);
  return { from, to: Math.min(Math.max(to, from + 1), node.to) };
}

export type ExpressionContext = {
  /** The list the expression belongs to and its position in it. */
  list: 'calculations' | 'rules';
  index: number;
  /** Where the expression text starts, inside its quotes, and the text from there to the cursor. */
  from: number;
  before: string;
  /** The whole expression as written in the document. */
  source: string;
};

const expressionLists: Record<string, ExpressionContext['list']> = {
  expression: 'calculations',
  when: 'rules',
  valueExpression: 'rules',
};

/** Whether `position` is inside one of the expression strings, and which one. */
export function expressionAt(tree: JsonTree, text: string, position: number): ExpressionContext | null {
  const string = tree.resolve(position, -1);
  if (string.name !== 'String' || position <= string.from || position >= string.to) return null;
  const property = string.parent;
  const key = property?.name === 'Property' ? propertyName(property, text) : null;
  const list = key ? expressionLists[key] : undefined;
  if (!property || !key || !list) return null;
  let owner = property.parent;
  if (key === 'valueExpression') owner = owner?.parent?.parent ?? null;
  const array = owner?.parent;
  const listProperty = array?.parent;
  if (
    !owner ||
    array?.name !== 'Array' ||
    listProperty?.name !== 'Property' ||
    propertyName(listProperty, text) !== list
  )
    return null;
  const index = valuesOf(array).findIndex((item) => item.from === owner.from);
  const from = string.from + 1;
  return { list, index, from, before: text.slice(from, position), source: text.slice(from, string.to - 1) };
}
