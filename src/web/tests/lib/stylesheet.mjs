import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';

/** A style sheet as the browser sees it: each local `@import` replaced by the file it names, in place. */
export function readStylesheet(path) {
    return readFileSync(path, 'utf8').replace(/^@import '(\.[^']+\.css)';$/gm, (_, target) =>
        readStylesheet(resolve(dirname(path), target)),
    );
}

/** The same sheet with every run of white space as one space, so a check does not depend on line breaks. */
export function oneLine(css) {
    return css.replace(/\s+/g, ' ');
}

/** Whether a file is one part of styles.css, so guards can treat the parts as that one owner. */
export function isStylePart(path) {
    return /[\\/]src[\\/]styles[\\/][^\\/]+\.css$/.test(path);
}
