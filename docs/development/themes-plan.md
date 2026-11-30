# Themes and front-end hardening: plan

Status: the six steps below are done; the lint follow-ups in step 5 remain. This records the design decisions so each pull request can be checked against them.

## Decisions

- **Themes:** Light, Dark, High contrast, and System. **Light stays the default**, so no screen changes until a
  person chooses. This keeps the agreed light baseline in `design-tokens.md`. Industrial display guidance favours
  muted grey backgrounds with saturated colour kept for abnormal states, so the dark palette needs review by
  operators before a release.
- **System** follows `prefers-contrast: more` first, then `prefers-color-scheme: dark`, otherwise Light.
- **High contrast** is black on white, for bright sunlight. Dark serves dim control rooms. People who need other
  contrast colours use Windows contrast themes, which the app supports through `forced-colors`.
- **The choice is stored per device** (`localStorage`), because consoles are shared and lighting belongs to the
  room. Invalid or unavailable storage falls back to the default.
- **No flash on load:** a small same-origin script in `<head>` sets the theme before the app starts. It is a file,
  not inline, so a `script-src 'self'` content security policy can allow it.
- **Status is never colour alone.** Labels and icon shapes stay in every theme.
- **`localization.ts` stays one file** while there is one language: one object gives duplicate-key type errors and
  the `MessageKey` type. Revisit when a second language arrives.

## Steps

1. Done: token and contrast guards run per theme.
2. Done: `styles.css` is split into ordered partials with identical built output.
3. Done: Dark and High contrast palettes with the Appearance control in the account menu.
4. Done: forced-colors support with an emulated browser check.
5. Done: `jsx-a11y` recommended rules and the `react-hooks` 7 recommended rules. Three hook rules stay off until
   the code they flag is reworked, one change per rule: `set-state-in-effect` (38 places, mostly loading state),
   `refs` (12) and `purity` (10, mostly "now" read while rendering relative times). An inline disable states its
   reason beside it.
6. Done: the Server sends a content security policy and related headers (`Security/SecurityHeaders.cs`), and
   Dependabot proposes monthly updates into `develop` once its file reaches the default branch. HTTP Strict
   Transport Security is not sent: it depends on how each site manages certificates and needs a deployment decision.

## Traps found in review

- The focus ring colour is also the selection bar, so it needs 3:1 on the selected-row fill too.
- The accent colour fills buttons, tints checkboxes and badges.
- The select chevron is an image with a fixed colour; each theme supplies its own.
- The code editor's default cursor and selection colours assume a light background.
- Style order settles ties, so splitting a style sheet must keep the order.
