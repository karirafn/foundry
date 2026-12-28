import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { issueQueryGuard } from './issue-query.guard';

@Component({ template: '' })
class BlankComponent {}

function setup(): Router {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([
        { path: '', pathMatch: 'full', canActivate: [issueQueryGuard], component: BlankComponent },
        {
          path: 'issues',
          canActivate: [issueQueryGuard],
          children: [
            { path: '', component: BlankComponent },
            { path: ':id', component: BlankComponent },
          ],
        },
      ]),
    ],
  });
  return TestBed.inject(Router);
}

describe('issueQueryGuard', () => {
  it.each([
    ['the Board', '/?issue=abc123'],
    ['History', '/issues?issue=abc123'],
  ])("redirects %s carrying ?issue= to the issue's page", async (_, url) => {
    // Arrange
    const router = setup();

    // Act
    await router.navigateByUrl(url);

    // Assert
    expect(router.url).toBe('/issues/abc123');
  });

  it('leaves a URL without ?issue= alone', async () => {
    // Arrange
    const router = setup();

    // Act
    await router.navigateByUrl('/issues?page=2');

    // Assert
    expect(router.url).toBe('/issues?page=2');
  });
});
