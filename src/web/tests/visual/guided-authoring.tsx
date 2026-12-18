import { createRoot } from 'react-dom/client';
import { client } from '../../src/api/generated/v1/client.gen';
import { NavigationLink } from '../../src/components/NavigationLink';
import { useNavCollapsed } from '../../src/components/useNavCollapsed';
import { t } from '../../src/localization';
import { ModuleReview } from '../../src/views/GuidedAuthoringPage';
import { GuidedSurfaceCardsPreview } from '../../src/views/GuidedSurfaceCardsPreview';
import '../../src/tokens.css';
import '../../src/styles.css';
import '@fontsource/roboto/400.css';
import '@fontsource/roboto/500.css';
import '@fontsource/roboto/700.css';

const view = new URLSearchParams(window.location.search).get('view');

client.setConfig({
  baseUrl: window.location.origin,
  fetch: async () =>
    Response.json({
      draftId: '8f52644a-daa0-4d1b-8949-cb20942b4dc8',
      revision: 1,
      packageSha256: 'a'.repeat(64),
      reviewedManifestJson: '{"displayName":"Fillage check"}',
      rulesJson: JSON.stringify({
        parameters: [{ id: 'LowFillage', unit: '%', default: 70, minimum: 0, maximum: 100, assignable: true }],
        calculations: [],
        rules: [
          { id: 'Low', when: 'PumpFillage < LowFillage', reason: 'Pump fillage is low.', outcomeCode: 'LOW_FILLAGE' },
        ],
      }),
      rulesEvidenceJson: JSON.stringify([
        { name: 'Low', values: { PumpFillage: 62 }, outcomeCode: 'LOW_FILLAGE', ruleId: 'Low', proposal: null },
      ]),
    }),
});

function AuthoringFixture() {
  const nav = useNavCollapsed();
  return (
    <div className={nav.narrow ? 'app-shell nav-phone' : 'app-shell'}>
      <aside className="navigation" hidden={nav.narrow}>
        <nav aria-label="Primary">
          <NavigationLink section="assets" current="authoring">
            {t('nav.assets')}
          </NavigationLink>
          <NavigationLink section="logic" current="authoring">
            {t('nav.logic')}
          </NavigationLink>
          <NavigationLink section="authoring" current="authoring">
            {t('nav.authoring')}
          </NavigationLink>
        </nav>
      </aside>
      <main className="content">
        <h1>{t('nav.authoring')}</h1>
        {view === 'surface-cards' ? (
          <GuidedSurfaceCardsPreview
            preview={{
              quality: 'Unknown',
              retrievedAtUtc: '2026-11-03T12:03:00Z',
              cards: [
                {
                  id: 'current',
                  kind: 'CURRENT',
                  capturedAtUtc: '2026-11-03T12:02:00Z',
                  positionUnit: 'in',
                  loadUnit: 'lb',
                  position: [0, 5, 12, 10, 2, 0],
                  load: [2200, 3100, 3600, 2700, 1950, 2200],
                },
              ],
            }}
          />
        ) : (
          <ModuleReview
            canApprove
            initialReviewReference="8f52644a-daa0-4d1b-8949-cb20942b4dc8/1"
            onRefresh={async () => {}}
          />
        )}
      </main>
    </div>
  );
}

createRoot(document.getElementById('root')!).render(<AuthoringFixture />);
