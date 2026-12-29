import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

const FONT_STYLESHEETS: readonly string[] = [
  ...[400, 500, 600].flatMap((w) => [`latin-${w}`, `latin-ext-${w}`].map((f) => `inter/${f}`)),
  ...[400, 600].flatMap((w) =>
    [`latin-${w}`, `latin-ext-${w}`].map((f) => `jetbrains-mono/${f}`),
  ),
].map((f) => `node_modules/@fontsource/${f}.css`);

describe('dashboard fonts are served from the app', () => {
  it('styles.scss has no remote @import', () => {
    // Arrange
    const css: string = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');

    // Act
    const remote: RegExpMatchArray | null = css.match(/@import\s+(url\()?\s*['"]?https?:/i);

    // Assert
    expect(remote).toBeNull();
  });

  it('the build lists the ten font stylesheets ahead of styles.scss', () => {
    // Arrange
    const angular = JSON.parse(readFileSync(resolve(process.cwd(), 'angular.json'), 'utf-8'));

    // Act
    const styles: string[] = angular.projects['foundry-web'].architect.build.options.styles;

    // Assert
    expect(styles).toEqual([...FONT_STYLESHEETS, 'src/styles.scss']);
  });
});
