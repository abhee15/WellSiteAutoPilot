import { createRoot } from 'react-dom/client';
import { App } from '../../src/App';
import '../../src/tokens.css';
import '../../src/styles.css';
import '@fontsource/roboto/400.css';
import '@fontsource/roboto/500.css';
import '@fontsource/roboto/700.css';

// The real shell with every destination, so the navigation is checked as people get it. ?open=1 opens the phone menu.
const permissions = [
  'assets.read',
  'logic.read',
  'logic.authoring.manage',
  'executions.read',
  'recommendations.read',
  'connections.read',
  'security.manage',
  'system.read',
];

window.fetch = async (input) => {
  const url = String(input instanceof Request ? input.url : input);
  if (url.includes('security/me'))
    return Response.json({
      userId: '55555555-5555-4555-8555-555555555555',
      identityName: 'FIELD\\operator',
      displayName: 'Field Operator',
      isActive: true,
      roles: [],
      permissions,
      assetScopeIds: [],
    });
  if (url.includes('system/health')) return Response.json({});
  if (url.includes('capabilities'))
    return Response.json({ canCreateRoot: false, canCreateUnderAuthorizedParents: false });
  return Response.json([]);
};

createRoot(document.getElementById('root')!).render(<App />);

if (new URLSearchParams(window.location.search).get('open') === '1') {
  const open = window.setInterval(() => {
    const menu = document.querySelector<HTMLButtonElement>('.nav-bar button');
    if (!menu || !document.querySelector('.navigation nav a')) return;
    window.clearInterval(open);
    menu.click();
  }, 50);
}
