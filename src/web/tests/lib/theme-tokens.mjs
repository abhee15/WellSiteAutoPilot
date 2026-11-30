import assert from 'node:assert/strict';

/**
 * Reads tokens.css one theme at a time. `:root` is the light theme and defines every token; each
 * `:root[data-theme='name']` block remaps colours on top of it.
 */
export function themes(css) {
    const source = css.replace(/\/\*[\s\S]*?\*\//g, '');
    const blocks = [...source.matchAll(/(?:^|\n)\s*:root(?:\[data-theme=['"]([\w-]+)['"]\])?\s*\{([^{}]*)\}/g)];
    const base = blocks.filter((block) => !block[1]);
    assert.equal(base.length, 1, 'tokens.css needs exactly one plain :root block');
    const light = definitions(base[0][2]);
    const result = [{ name: 'light', own: light, vars: light }];
    for (const [, name, body] of blocks.filter((block) => block[1])) {
        assert.ok(!result.some((theme) => theme.name === name), 'Theme defined twice: ' + name);
        const own = definitions(body);
        result.push({ name, own, vars: new Map([...light, ...own]) });
    }
    return result;
}

function definitions(body) {
    const vars = new Map();
    for (const match of body.matchAll(/(--[\w-]+)\s*:\s*((?:"[^"]*"|'[^']*'|[^;"'])+);/g)) {
        assert.ok(!vars.has(match[1]), 'Duplicate token: ' + match[1]);
        vars.set(match[1], match[2].trim());
    }
    return vars;
}

/**
 * What each theme must and must not define. A theme that misses a colour would silently inherit the light
 * one, and a palette primitive defined inside a theme would change meaning between themes.
 */
export function themeProblems(all) {
    const [light, ...others] = all;
    const themed = (name) => name.startsWith('--color-') || name === '--icon-chevron-down';
    const optional = new Set(['--focus-ring-width']);
    const required = [...light.own.keys()].filter(themed);
    return others.flatMap(({ name, own }) => [
        ...required.filter((token) => !own.has(token)).map((token) => `${name}: missing ${token}`),
        ...[...own.keys()]
            .filter((token) => !optional.has(token) && !required.includes(token))
            .map((token) => `${name}: ${token} does not belong in a theme block`),
    ]);
}

/** The final value of a token inside one theme. */
export function resolveToken(vars, name) {
    let value = vars.get(name);
    assert.ok(value, 'Unknown design token: ' + name);
    for (let hops = 0; hops < 6; hops += 1) {
        const reference = /^var\((--[\w-]+)\)$/.exec(value);
        if (!reference) return value;
        value = vars.get(reference[1]);
        assert.ok(value, 'Unresolved token reference: ' + reference[1]);
    }
    assert.fail('Cyclic design token: ' + name);
}

export function contrastRatio(foreground, background) {
    const [lighter, darker] = [luminance(foreground), luminance(background)].sort((a, b) => b - a);
    return (lighter + 0.05) / (darker + 0.05);
}

function luminance(hex) {
    assert.match(hex, /^#[0-9a-f]{6}$/i, 'Contrast checks need an opaque #rrggbb colour, got ' + hex);
    const [red, green, blue] = [1, 3, 5]
        .map((index) => parseInt(hex.slice(index, index + 2), 16) / 255)
        .map((channel) => (channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4));
    return red * 0.2126 + green * 0.7152 + blue * 0.0722;
}
