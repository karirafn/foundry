import { SETUP_ROUTES } from './setup.routes';

describe('SETUP_ROUTES', () => {
  it('titles the setup route Setup', () => {
    expect(SETUP_ROUTES[0].title).toBe('Setup');
  });
});
