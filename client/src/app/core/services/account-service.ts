import { HttpClient } from '@angular/common/http';
import { inject, Injectable, signal } from '@angular/core';
import { tap, catchError, of } from 'rxjs';
import { environment } from '../../../environments/environment';
import { LoginCreds, User } from '../../types/user';
import { Router, RouteReuseStrategy } from '@angular/router';
import { CachedRouteReuseStrategy } from '../routing/cached-route-reuse-strategy';

@Injectable({
  providedIn: 'root',
})
export class AccountService {
  private http = inject(HttpClient);
  private baseUrl = environment.apiUrl;
  currentUser = signal<User | null>(this.loadUser());
  private router = inject(Router);
  private reuse = inject(RouteReuseStrategy) as CachedRouteReuseStrategy;
  private expiryTimer?: ReturnType<typeof setInterval>;

  constructor() {
    this.watchExpiry();
  }

  private tokenExpiresAt(token: string): number {
    try {
      const payload = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
      const exp = JSON.parse(atob(payload)).exp;
      return typeof exp === 'number' ? exp * 1000 : 0;
    } catch {
      return 0;
    }
  }

  private isExpired(user: User) {
    return Date.now() >= this.tokenExpiresAt(user.token);
  }

  private watchExpiry() {
    clearInterval(this.expiryTimer);
    if (!this.currentUser()) return;

    this.expiryTimer = setInterval(() => {
      const user = this.currentUser();
      if (user && this.isExpired(user)) this.sessionExpired();
    }, 30000);
  }

  private clearSession() {
    clearInterval(this.expiryTimer);
    localStorage.removeItem('user');
    localStorage.removeItem('loginDay');
    this.reuse.clear();
    this.currentUser.set(null);
  }

  sessionExpired() {
    if (!this.currentUser()) return;
    this.clearSession();
    window.location.replace('/login');
  }

  login(creds: LoginCreds) {
    return this.http.post<User>(this.baseUrl + 'account/login', creds).pipe(
      tap((user) => {
        if (user) this.setCurrentUser(user);
      })
    );
  }

  changePassword(currentPassword: string, newPassword: string) {
    return this.http.put(this.baseUrl + 'account/password', { currentPassword, newPassword });
  }

  setCurrentUser(user: User) {
    this.reuse.clear();
    localStorage.setItem('user', JSON.stringify(user));
    this.currentUser.set(user);
    this.watchExpiry();
  }

  logout() {
    const user = this.currentUser();
    const finish = () => {
      this.clearSession();
      localStorage.removeItem('ticketId');
      this.router.navigateByUrl('/take-ticket');
    };

    if (!user || this.isExpired(user)) {
      finish();
      return;
    }

    this.http.post(this.baseUrl + 'account/logout', {}).pipe(
      catchError(() => of(null))
    ).subscribe(() => finish());
  }

  homeFor(role?: string) {
    switch (role) {
      case 'Admin': return '/dashboard';
      case 'Employee': return '/counter-panel';
      default: return '/take-ticket';
    }
  }

  private loadUser(): User | null {
    const json = localStorage.getItem('user');
    if (!json) return null;

    const user: User = JSON.parse(json);
    if (this.isExpired(user)) {
      localStorage.removeItem('user');
      localStorage.removeItem('loginDay');
      return null;
    }
    return user;
  }
}