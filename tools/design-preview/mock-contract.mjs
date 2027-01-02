// Holds the preview mock to the Server's own API description, so the pages the browser reviews are drawn from data
// the real Server could send. Without it the mock drifts: a response loses a field the page now needs, or a new
// endpoint is answered with an empty list, and every screenshot and audit reviews an error state instead of the page.
//
// The description comes from the Server's OpenAPI document (artifacts/openapi/v1/server.json, written by building the
// Server). It lists every property of every response, marks the ones that may be null, and rejects properties it does
// not list. Strings and lists are marked nullable throughout, so the check is deliberately about shape: a value property
// or nested object the page relies on is present, no property is invented or left over from an old contract, types
// match and enum values are ones the Server knows.
//
// Two things the document cannot say are taken from the Server source instead: an object property may be null (the
// document never marks a reference nullable), and a property marked JsonIgnore(WhenWritingNull) is left out rather
// than sent as null, so it may be missing.
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const defaultSpecPath = new URL('../../artifacts/openapi/v1/server.json', import.meta.url);
const serverSource = fileURLToPath(new URL('../../src/server/', import.meta.url));

function csharpFiles(dir) {
  return readdirSync(dir).flatMap(name => {
    const file = join(dir, name);
    if (statSync(file).isDirectory()) return ['bin', 'obj'].includes(name) ? [] : csharpFiles(file);
    return name.endsWith('.cs') ? [file] : [];
  });
}

/** JSON names of the properties the Server leaves out when they are null. */
export function omittedWhenNull(dir = serverSource) {
  if (!existsSync(dir)) return new Set();
  const names = new Set();
  const pattern = /WhenWritingNull\)\]\s*(?:public\s+)?[\w<>?,.[\]\s]+?\s(\w+)\s*(?:=|,|\)|\{)/g;
  for (const file of csharpFiles(dir)) {
    for (const match of readFileSync(file, 'utf8').matchAll(pattern)) names.add(match[1][0].toLowerCase() + match[1].slice(1));
  }
  return names;
}

export function loadSpec(file = defaultSpecPath) {
  if (!existsSync(file)) return null;
  const spec = JSON.parse(readFileSync(file, 'utf8'));
  Object.defineProperty(spec, 'omittedWhenNull', { value: omittedWhenNull(), enumerable: false });
  return spec;
}

const templates = new WeakMap();
function routesOf(spec) {
  if (!templates.has(spec)) {
    const routes = Object.entries(spec.paths).map(([template, operations]) => ({
      template,
      operations,
      params: (template.match(/\{[^}]+\}/g) ?? []).length,
      pattern: new RegExp('^' + template.replace(/[.*+?^$()|[\]\\]/g, '\\$&').replace(/\\?\{[^}]+\\?\}/g, '[^/]+') + '$'),
    }));
    // A literal segment wins over a parameter: /assets/owners before /assets/{id}.
    routes.sort((a, b) => a.params - b.params);
    templates.set(spec, routes);
  }
  return templates.get(spec);
}

/** The documented operation for a request, or null when the Server has no such endpoint. */
export function findOperation(spec, method, pathname) {
  const route = routesOf(spec).find(item => item.pattern.test(pathname));
  const operation = route?.operations[method.toLowerCase()];
  return operation ? { template: route.template, operation } : null;
}

function responseSchema(operation, status) {
  const response = operation.responses?.[String(status)];
  return response?.content?.['application/json']?.schema ?? null;
}

function resolve(spec, schema) {
  let current = schema;
  for (let depth = 0; current?.$ref && depth < 20; depth++) {
    current = current.$ref.replace(/^#\//, '').split('/').reduce((node, key) => node?.[key], spec);
  }
  return current ?? {};
}

const typeOf = value => value === null ? 'null' : Array.isArray(value) ? 'array' : typeof value;

/** Every way a value differs from its schema, as "path: problem" lines. */
export function validate(spec, schema, value, at = '$') {
  // A reference to another schema is a C# class or record, which the Server sends as null when it has none.
  const nullable = Boolean(schema?.nullable || schema?.$ref);
  const target = resolve(spec, schema);
  if (value === null) return nullable || target.nullable ? [] : [`${at}: is null, which the API never sends`];
  for (const key of ['oneOf', 'anyOf']) {
    if (target[key]) {
      const results = target[key].map(option => validate(spec, option, value, at));
      return results.some(result => result.length === 0) ? [] : results.sort((a, b) => a.length - b.length)[0];
    }
  }
  if (target.allOf) return target.allOf.flatMap(part => validate(spec, part, value, at));
  const problems = [];
  switch (target.type) {
    case 'object': {
      if (typeOf(value) !== 'object') return [`${at}: is ${typeOf(value)}, the API sends an object`];
      const properties = target.properties ?? {};
      for (const [name, property] of Object.entries(properties)) {
        if (value[name] === undefined) {
          if (!spec.omittedWhenNull?.has(name)) problems.push(`${at}.${name}: is missing, the API always sends it`);
          continue;
        }
        problems.push(...validate(spec, property, value[name], `${at}.${name}`));
      }
      if (target.additionalProperties === false) {
        for (const name of Object.keys(value)) {
          if (!(name in properties)) problems.push(`${at}.${name}: is not part of the API`);
        }
      } else if (typeof target.additionalProperties === 'object') {
        for (const [name, item] of Object.entries(value)) {
          problems.push(...validate(spec, target.additionalProperties, item, `${at}.${name}`));
        }
      }
      return problems;
    }
    case 'array':
      if (!Array.isArray(value)) return [`${at}: is ${typeOf(value)}, the API sends a list`];
      return value.flatMap((item, index) => validate(spec, target.items ?? {}, item, `${at}[${index}]`));
    case 'string':
      if (typeof value !== 'string') return [`${at}: is ${typeOf(value)}, the API sends text`];
      if (target.enum && !target.enum.includes(value)) return [`${at}: "${value}" is not one of ${target.enum.join(', ')}`];
      return [];
    case 'integer':
      return Number.isInteger(value) ? [] : [`${at}: is ${typeOf(value)}, the API sends a whole number`];
    case 'number':
      return typeof value === 'number' ? [] : [`${at}: is ${typeOf(value)}, the API sends a number`];
    case 'boolean':
      return typeof value === 'boolean' ? [] : [`${at}: is ${typeOf(value)}, the API sends true or false`];
    default:
      return [];
  }
}

/**
 * Checks one answer the mock gave. Returns problems as lines; an endpoint the Server does not have is a problem too,
 * because a page that calls it would fail against the real Server.
 */
export function checkResponse(spec, method, pathname, status, body) {
  const found = findOperation(spec, method, pathname);
  if (!found) return [`${method} ${pathname}: the Server has no such endpoint`];
  const schema = responseSchema(found.operation, status);
  if (!schema) return [];
  // Repeated items share their problems; a list of 2,000 assets with one missing field is one line, not 2,000.
  const lines = validate(spec, schema, body).map(line => line.replace(/\[\d+\]/g, '[]'));
  return [...new Set(lines)].map(line => `${method} ${found.template} ${line}`);
}
