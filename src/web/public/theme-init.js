// Applies the saved theme before the first paint. It must agree with src/theme.ts; a test checks that it does.
(function () {
  var choice = 'light';
  try {
    choice = window.localStorage.getItem('wsa.theme.v1') || 'light';
  } catch {
    // Storage is unavailable, so the default theme applies.
  }
  document.documentElement.dataset.theme = choice === 'dark' || choice === 'contrast' ? choice : 'light';
})();
