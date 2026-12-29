import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

function parseHex(css: string, token: string): string {
  const match = css.match(new RegExp(`${token}(?![\\w-]):\\s*(#[0-9a-fA-F]{6})`));
  if (!match) {
    throw new Error(`Token ${token} not found in stylesheet`);
  }
  return match[1];
}

function relativeLuminance(hex: string): number {
  const r = parseInt(hex.slice(1, 3), 16) / 255;
  const g = parseInt(hex.slice(3, 5), 16) / 255;
  const b = parseInt(hex.slice(5, 7), 16) / 255;

  const toLinear = (c: number): number =>
    c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);

  return 0.2126 * toLinear(r) + 0.7152 * toLinear(g) + 0.0722 * toLinear(b);
}

function contrastRatio(hex1: string, hex2: string): number {
  const l1 = relativeLuminance(hex1);
  const l2 = relativeLuminance(hex2);
  const lighter = Math.max(l1, l2);
  const darker = Math.min(l1, l2);
  return (lighter + 0.05) / (darker + 0.05);
}

describe('WCAG 1.4.11 Non-text Contrast — --fd-border-control token', () => {
  let css: string;
  let borderControl: string;
  let bgCard: string;
  let bgCardHover: string;
  let bgPage: string;

  beforeAll(() => {
    // Arrange — parse token values from the real stylesheet (cwd is the Angular project root)
    css = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');
    borderControl = parseHex(css, '--fd-border-control');
    bgCard = parseHex(css, '--fd-bg-card');
    bgCardHover = parseHex(css, '--fd-bg-card-hover');
    bgPage = parseHex(css, '--fd-bg-page');
  });

  it('--fd-border-control meets 3:1 contrast against --fd-bg-card', () => {
    // Act
    const ratio = contrastRatio(borderControl, bgCard);

    // Assert
    expect(ratio).toBeGreaterThanOrEqual(3);
  });

  it('--fd-border-control meets 3:1 contrast against --fd-bg-card-hover', () => {
    // Act
    const ratio = contrastRatio(borderControl, bgCardHover);

    // Assert
    expect(ratio).toBeGreaterThanOrEqual(3);
  });

  it('--fd-border-control meets 3:1 contrast against --fd-bg-page', () => {
    // Validates the border against the input's interior fill (the inward face).
    // The --fd-bg-card and --fd-bg-card-hover assertions above are the normative
    // WCAG 1.4.11 adjacent-surface checks against the surrounding card surface.
    // Act
    const ratio = contrastRatio(borderControl, bgPage);

    // Assert
    expect(ratio).toBeGreaterThanOrEqual(3);
  });
});

describe('WCAG contrast — every --fd-text-* and --fd-graphic-* token', () => {
  const css = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');
  const surfaces: Record<string, string> = {
    '--fd-bg-page': parseHex(css, '--fd-bg-page'),
    '--fd-bg-card': parseHex(css, '--fd-bg-card'),
    '--fd-bg-card-hover': parseHex(css, '--fd-bg-card-hover'),
  };

  const declarations: { name: string; value: string; minimum: number }[] = [];
  for (const match of css.matchAll(/(--fd-(?:text|graphic)-[\w-]+)\s*:\s*([^;]+);/g)) {
    declarations.push({
      name: match[1],
      value: match[2].trim().replace(/\s*\/\*.*$/, ''),
      minimum: match[1].startsWith('--fd-text-') ? 4.5 : 3,
    });
  }

  it('finds text and graphic tokens', () => {
    expect(declarations.some((d) => d.name.startsWith('--fd-text-'))).toBe(true);
    expect(declarations.some((d) => d.name.startsWith('--fd-graphic-'))).toBe(true);
  });

  for (const { name, value, minimum } of declarations) {
    for (const [surfaceName, surface] of Object.entries(surfaces)) {
      it(`${name} is a hex colour and meets ${minimum}:1 against ${surfaceName}`, () => {
        expect(value).toMatch(/^#[0-9a-fA-F]{6}$/);
        expect(contrastRatio(value, surface)).toBeGreaterThanOrEqual(minimum);
      });
    }
  }
});

describe('WCAG 1.4.11 Non-text Contrast — started bar segments against --fd-progress-track', () => {
  const css = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');
  const track = parseHex(css, '--fd-progress-track');

  for (const token of ['--fd-text-warning', '--fd-text-secondary']) {
    it(`${token} meets 3:1 against --fd-progress-track`, () => {
      expect(contrastRatio(parseHex(css, token), track)).toBeGreaterThanOrEqual(3);
    });
  }
});

// Machado, Oliveira & Fernandes (2009) simulation matrices at severity 1.0, applied to linear RGB.
const CVD_SIMULATIONS: Record<string, number[][]> = {
  protanopia: [
    [0.152286, 1.052583, -0.204868],
    [0.114503, 0.786281, 0.099216],
    [-0.003882, -0.048116, 1.051998],
  ],
  deuteranopia: [
    [0.367322, 0.860646, -0.227968],
    [0.280085, 0.672501, 0.047413],
    [-0.01182, 0.04294, 0.968881],
  ],
  tritanopia: [
    [1.255528, -0.076749, -0.178779],
    [-0.078411, 0.930809, 0.147602],
    [0.004733, 0.691367, 0.3039],
  ],
};

function linearRgb(hex: string): number[] {
  return [1, 3, 5].map((i) => {
    const c = parseInt(hex.slice(i, i + 2), 16) / 255;
    return c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
  });
}

function simulate(rgb: number[], matrix: number[][]): number[] {
  return matrix.map((row) => Math.min(1, Math.max(0, row[0] * rgb[0] + row[1] * rgb[1] + row[2] * rgb[2])));
}

/** CIELAB under D65 from linear sRGB. */
function toLab([r, g, b]: number[]): [number, number, number] {
  const x = (0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / 0.95047;
  const y = 0.2126729 * r + 0.7151522 * g + 0.072175 * b;
  const z = (0.0193339 * r + 0.119192 * g + 0.9503041 * b) / 1.08883;
  const f = (t: number): number => (t > 216 / 24389 ? Math.cbrt(t) : ((24389 / 27) * t + 16) / 116);
  return [116 * f(y) - 16, 500 * (f(x) - f(y)), 200 * (f(y) - f(z))];
}

/** CIEDE2000 colour difference (Sharma, Wu & Dalal 2005). */
function deltaE2000([l1, a1, b1]: number[], [l2, a2, b2]: number[]): number {
  const rad = Math.PI / 180;
  const c1 = Math.hypot(a1, b1);
  const c2 = Math.hypot(a2, b2);
  const cMean = (c1 + c2) / 2;
  const g = 0.5 * (1 - Math.sqrt(cMean ** 7 / (cMean ** 7 + 25 ** 7)));
  const a1p = (1 + g) * a1;
  const a2p = (1 + g) * a2;
  const c1p = Math.hypot(a1p, b1);
  const c2p = Math.hypot(a2p, b2);
  const hue = (a: number, b: number): number => {
    if (a === 0 && b === 0) {
      return 0;
    }
    const h = Math.atan2(b, a) / rad;
    return h < 0 ? h + 360 : h;
  };
  const h1 = hue(a1p, b1);
  const h2 = hue(a2p, b2);
  let dh = 0;
  if (c1p * c2p !== 0) {
    dh = h2 - h1;
    dh = dh > 180 ? dh - 360 : dh < -180 ? dh + 360 : dh;
  }
  const dL = l2 - l1;
  const dC = c2p - c1p;
  const dH = 2 * Math.sqrt(c1p * c2p) * Math.sin((dh / 2) * rad);
  const lMean = (l1 + l2) / 2;
  const cpMean = (c1p + c2p) / 2;
  let hMean = h1 + h2;
  if (c1p * c2p !== 0) {
    hMean = Math.abs(h1 - h2) > 180 ? (h1 + h2 + (h1 + h2 < 360 ? 360 : -360)) / 2 : (h1 + h2) / 2;
  }
  const t =
    1 -
    0.17 * Math.cos((hMean - 30) * rad) +
    0.24 * Math.cos(2 * hMean * rad) +
    0.32 * Math.cos((3 * hMean + 6) * rad) -
    0.2 * Math.cos((4 * hMean - 63) * rad);
  const sL = 1 + (0.015 * (lMean - 50) ** 2) / Math.sqrt(20 + (lMean - 50) ** 2);
  const sC = 1 + 0.045 * cpMean;
  const sH = 1 + 0.015 * cpMean * t;
  const dTheta = 30 * Math.exp(-(((hMean - 275) / 25) ** 2));
  const rC = 2 * Math.sqrt(cpMean ** 7 / (cpMean ** 7 + 25 ** 7));
  const rT = -rC * Math.sin(2 * dTheta * rad);
  return Math.sqrt((dL / sL) ** 2 + (dC / sC) ** 2 + (dH / sH) ** 2 + rT * (dC / sC) * (dH / sH));
}

describe('CIEDE2000', () => {
  it('matches a published reference pair', () => {
    // Sharma, Wu & Dalal (2005), test data pair 1: ΔE00 = 2.0425.
    expect(deltaE2000([50, 2.6772, -79.7751], [50, 0, -82.7485])).toBeCloseTo(2.0425, 4);
  });
});

describe('Statistics categorical series --fd-series-*', () => {
  const css = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');
  const card = parseHex(css, '--fd-bg-card');
  const series = [1, 2, 3, 4, 5].map((n) => ({ name: `--fd-series-${n}`, hex: parseHex(css, `--fd-series-${n}`) }));
  const pairs = series.flatMap((a, i) => series.slice(i + 1).map((b) => [a, b] as const));

  for (const { name, hex } of series) {
    it(`${name} meets 3:1 against --fd-bg-card`, () => {
      expect(contrastRatio(hex, card)).toBeGreaterThanOrEqual(3);
    });
  }

  for (const [a, b] of pairs) {
    it(`${a.name} and ${b.name} differ by ΔE00 >= 20 with normal vision`, () => {
      expect(deltaE2000(toLab(linearRgb(a.hex)), toLab(linearRgb(b.hex)))).toBeGreaterThanOrEqual(20);
    });

    for (const [deficiency, matrix] of Object.entries(CVD_SIMULATIONS)) {
      it(`${a.name} and ${b.name} differ by ΔE00 >= 10 under ${deficiency}`, () => {
        const simulatedA = toLab(simulate(linearRgb(a.hex), matrix));
        const simulatedB = toLab(simulate(linearRgb(b.hex), matrix));
        expect(deltaE2000(simulatedA, simulatedB)).toBeGreaterThanOrEqual(10);
      });
    }
  }
});

describe('Statistics outcome colours --fd-series-2 (Merged) and --fd-graphic-muted (Closed)', () => {
  const css = readFileSync(resolve(process.cwd(), 'src/styles.scss'), 'utf-8');
  const merged = parseHex(css, '--fd-series-2');
  const closed = parseHex(css, '--fd-graphic-muted');

  it('differ by ΔE00 >= 20 with normal vision', () => {
    expect(deltaE2000(toLab(linearRgb(merged)), toLab(linearRgb(closed)))).toBeGreaterThanOrEqual(20);
  });

  for (const [deficiency, matrix] of Object.entries(CVD_SIMULATIONS)) {
    it(`differ by ΔE00 >= 10 under ${deficiency}`, () => {
      const simulatedMerged = toLab(simulate(linearRgb(merged), matrix));
      const simulatedClosed = toLab(simulate(linearRgb(closed), matrix));
      expect(deltaE2000(simulatedMerged, simulatedClosed)).toBeGreaterThanOrEqual(10);
    });
  }
});
