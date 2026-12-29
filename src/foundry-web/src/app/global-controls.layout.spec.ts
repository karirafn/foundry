describe('global control styles', () => {
  const mount = (tag: string, type?: string): HTMLElement => {
    const el = document.createElement(tag);
    if (type) {
      (el as HTMLInputElement).type = type;
    }
    document.body.appendChild(el);
    return el;
  };

  afterEach(() => {
    document.body.querySelectorAll('button, input, select').forEach((el) => el.remove());
  });

  for (const tag of ['button', 'input', 'select']) {
    it(`computes the body font-family for a bare ${tag}`, () => {
      const el = mount(tag);

      expect(getComputedStyle(el).fontFamily).toBe(getComputedStyle(document.body).fontFamily);
    });
  }

  it('declares a dark colour scheme on the root', () => {
    expect(getComputedStyle(document.documentElement).colorScheme).toBe('dark');
  });

  it('tints checkboxes and radios with the link colour', () => {
    const probe = document.createElement('span');
    probe.style.color = 'var(--fd-text-link)';
    document.body.appendChild(probe);
    const link = getComputedStyle(probe).color;
    probe.remove();

    expect(getComputedStyle(mount('input', 'checkbox')).accentColor).toBe(link);
    expect(getComputedStyle(mount('input', 'radio')).accentColor).toBe(link);
  });
});
