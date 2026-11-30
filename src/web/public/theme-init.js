// Applies the saved theme before the first paint. It must agree with src/theme.ts; a test checks that it does.
(function () {
  var choice = 'light';
  try {
    choice = window.localStorage.getItem('wsa.theme.v1') || 'light';
  } catch {
    // Storage is unavailable, so the default theme applies.
  }
  var theme = choice === 'dark' || choice === 'contrast' ? choice : 'light';
  if (choice === 'system' && window.matchMedia) {
    if (window.matchMedia('(prefers-contrast: more)').matches) theme = 'contrast';
    else if (window.matchMedia('(prefers-color-scheme: dark)').matches) theme = 'dark';
  }
  document.documentElement.dataset.theme = theme;
})();
