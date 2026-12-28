import { safeReturnUrl } from './return-url';

describe('safeReturnUrl', () => {
  it.each([
    ['/', '/'],
    ['/issues/42?tab=log', '/issues/42?tab=log'],
    ['/settings/accounts#token', '/settings/accounts#token'],
  ])('follows the dashboard path %s', (returnUrl, expected) => {
    // Act
    const target = safeReturnUrl(returnUrl);

    // Assert
    expect(target).toBe(expected);
  });

  it.each([
    [null],
    [''],
    ['https://attacker.example/'],
    ['//attacker.example'],
    ['/\\attacker.example'],
    ['issues'],
    ['javascript:alert(1)'],
    ['/sign-in'],
    ['/sign-in?returnUrl=%2F'],
  ])('replaces %s with /', (returnUrl) => {
    // Act
    const target = safeReturnUrl(returnUrl);

    // Assert
    expect(target).toBe('/');
  });
});
