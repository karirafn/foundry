import { TestBed } from '@angular/core/testing';
import { SignInRedirect } from './sign-in-redirect.service';
import { FakeBrowserLocation, provideFakeBrowserLocation } from '../testing/fake-browser-location';

function setup(location: FakeBrowserLocation): SignInRedirect {
  TestBed.configureTestingModule({ providers: [provideFakeBrowserLocation(location)] });
  return TestBed.inject(SignInRedirect);
}

describe('SignInRedirect', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads the sign-in page with the current path and query as the return URL', () => {
    // Arrange
    const location = new FakeBrowserLocation('/issues/42', '?tab=log&x=a b');
    const redirect = setup(location);

    // Act
    redirect.go();

    // Assert
    expect(location.assigned).toEqual(['/sign-in?returnUrl=%2Fissues%2F42%3Ftab%3Dlog%26x%3Da%20b']);
  });

  it('navigates once however many times it is asked', () => {
    // Arrange
    const location = new FakeBrowserLocation('/settings');
    const redirect = setup(location);

    // Act
    redirect.go();
    redirect.go();
    redirect.go();

    // Assert
    expect(location.assigned).toEqual(['/sign-in?returnUrl=%2Fsettings']);
  });

  it('stays put on the sign-in page itself', () => {
    // Arrange
    const location = new FakeBrowserLocation('/sign-in', '?returnUrl=%2F');
    const redirect = setup(location);

    // Act
    redirect.go();

    // Assert
    expect(location.assigned).toEqual([]);
  });
});
