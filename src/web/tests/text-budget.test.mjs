import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import { createServer } from 'vite';

// Less text on the page is a design goal (docs/design/text-reduction-plan.md). This is a ratchet: the number of long
// interface strings may only go down. When you shorten or remove some, lower the budget to the new count; a new long
// string needs a reason in review, and room in the budget that someone else freed.
const WORDS = 18;
const BUDGET = 112;

let vite, messages;
before(async () => {
    vite = await createServer({ server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
    messages = (await vite.ssrLoadModule('/src/localization.ts')).englishMessages;
});
after(async () => {
    await vite?.close();
});

test(`interface strings of ${WORDS} or more words do not grow past the budget`, () => {
    const long = Object.entries(messages).filter(([, text]) => text.split(/\s+/).length >= WORDS);
    assert.ok(
        long.length <= BUDGET,
        `${long.length} long strings, budget ${BUDGET}. Shorten, or see the plan. Longest first:\n` +
            long
                .sort((a, b) => b[1].length - a[1].length)
                .slice(0, 15)
                .map(([k, v]) => `  ${k}: ${v.split(/\s+/).length} words`)
                .join('\n'),
    );
});
