import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { AccountService } from '../services/account-service';

export const jwtInterceptor: HttpInterceptorFn = (req, next) => {
  const accountService = inject(AccountService);
  const user = accountService.currentUser();

  if (user) {
    req = req.clone({
      setHeaders: { Authorization: `Bearer ${user.token}` },
    });
  }

  return next(req).pipe(
    catchError((error: HttpErrorResponse) => {
     if (user && error.status === 401) accountService.sessionExpired();
      return throwError(() => error);
    })
  );
};