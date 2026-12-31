import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer } from 'vite';

let vite;
let components;
let localization;

before(async () => {
  vite = await createServer({
    server: { middlewareMode: true },
    appType: 'custom',
    logLevel: 'silent',
  });
  components = await vite.ssrLoadModule('/src/App.tsx');
  localization = await vite.ssrLoadModule('/src/localization.ts');
});

after(async () => {
  await vite?.close();
});

const operator = {
  userId: 'operator-id',
  identityName: 'SITE\\operator',
  displayName: 'Control Room Operator',
  isActive: true,
  permissions: ['assets.read', 'executions.read'],
  roleNames: ['Operator'],
};
const menu = user => renderToStaticMarkup(createElement(components.UserMenu, { user, isLoading: false }));
const panelText = markup => markup.slice(markup.indexOf('user-panel')).replace(/<[^>]+>/g, ' ').replace(/\s+/g, ' ');

test('the account menu shows who is signed in and their role, then Appearance', () => {
  const markup = menu(operator);
  assert.match(markup, /<details/);
  assert.match(markup, /<summary/);
  const text = panelText(markup);
  assert.match(text, /Control Room Operator SITE\\operator Operator Appearance/);
});

test('the account menu leaves out what tells the person nothing', () => {
  // Retired on purpose: the panel only opens for a signed-in, active person; a permission count says nothing about
  // what they can do (the role does); and the server deciding access is a fact for developers, not an operator.
  const text = panelText(menu(operator));
  for (const retired of [/Operator session/, /\bAccount\b/, /\bActive\b/, /\bIdentity\b/, /capabilit/i, /authoritative/i,
    /server-side/i, /\b2\b/])
    assert.doesNotMatch(text, retired);
});

test('a role-free or name-only session shows only what it has, without repeating the name', () => {
  const text = panelText(menu({ ...operator, displayName: null, roleNames: [] }));
  assert.equal(text.match(/SITE\\operator/g)?.length, 1, 'the sign-in name shows once when it is also the display name');
  assert.doesNotMatch(text, /Operator Appearance/);
  assert.match(panelText(menu({ ...operator, roleNames: ['Engineer', 'Operator'] })), /Engineer, Operator/);
});

test('Manage access and roles shows only to people who can manage access', () => {
  assert.doesNotMatch(menu(operator), /Manage access and roles/);
  assert.match(menu({ ...operator, permissions: [...operator.permissions, 'security.manage'] }), /Manage access and roles/);
});

test('missing session does not show roles or prior authorized data', () => {
  const markup = renderToStaticMarkup(
    createElement(components.UserMenu, { user: null, isLoading: false }),
  );
  assert.match(markup, /Session unavailable/);
  assert.match(markup, /User details are unavailable/);
  assert.doesNotMatch(markup, /Operator, Engineer/);
  assert.doesNotMatch(markup, /2 assigned/);
});

test('responsive links retain accessible full labels and active-page semantics', () => {
  const current = renderToStaticMarkup(
    createElement(components.NavigationLink, {
      section: 'operations',
      current: 'operations',
      children: 'Runs',
    }),
  );
  const other = renderToStaticMarkup(
    createElement(components.NavigationLink, {
      section: 'assets',
      current: 'operations',
      children: 'Assets',
    }),
  );

  assert.match(current, /aria-current="page"/);
  assert.match(current, /aria-label="Runs"/);
  assert.match(current, /<svg [^>]*class="[^"]*nav-icon"[^>]*aria-hidden="true"/);
  assert.match(other, /aria-label="Assets"/);
  assert.match(other, /<svg [^>]*class="[^"]*nav-icon"[^>]*aria-hidden="true"/);
  assert.doesNotMatch(other, /aria-current="page"/);
});


test('English message catalog provides typed operator copy and interpolation', () => {
  assert.equal(localization.t('session.label', { name: 'Alex Rivera' }), 'Current user: Alex Rivera');
  assert.equal(localization.t('adapterReference.readingCount', { count: 1 }), '1 reading');
  assert.equal(localization.t('adapterReference.readingCount', { count: 2 }), '2 readings');
  assert.equal(
    localization.t('refresh.runtimeFailed', { status: 503 }),
    'Runtime data request failed (503). Previous data may be stale.',
  );
});
