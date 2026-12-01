import { Routes } from '@angular/router';
import { Login } from './features/account/login/login';
import { TakeTicket } from './features/client/take-ticket/take-ticket';
import { ActiveCounters } from './features/display/active-counters/active-counters';
import { authGuard } from './core/guards/auth-guard';
import { roleGuard } from './core/guards/role-guard';
import { guestGuard } from './core/guards/guest-guard';
import { clientOnlyGuard } from './core/guards/client-only-guard';

export const routes: Routes = [
  { path: 'login', component: Login, canActivate: [guestGuard] },
  { path: 'display', component: ActiveCounters },
  { path: 'take-ticket', component: TakeTicket, canActivate: [clientOnlyGuard] },

  {
    path: 'dashboard',
    loadComponent: () => import('./features/admin/dashboard/dashboard').then((m) => m.Dashboard),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Admin'] },
  },
  {
    path: 'counter-panel',
    loadComponent: () => import('./features/employee/counter-panel/counter-panel').then((m) => m.CounterPanel),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Employee'] },
  },
  {
    path: 'my-leave',
    loadComponent: () => import('./features/employee/my-leave/my-leave/my-leave').then((m) => m.MyLeave),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Employee'] },
  },
  {
    path: 'manage-services',
    loadComponent: () => import('./features/admin/manage-services/manage-services').then((m) => m.ManageServices),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Admin'] },
  },
  {
    path: 'manage-counters',
    loadComponent: () => import('./features/admin/manage-counters/manage-counters').then((m) => m.ManageCounters),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Admin'] },
  },
  {
    path: 'manage-employees',
    loadComponent: () => import('./features/admin/manage-employees/manage-employees').then((m) => m.ManageEmployees),
    canActivate: [authGuard, roleGuard],
    data: { roles: ['Admin'] },
  },{
  path: 'queue-overview',
  loadComponent: () => import('./features/admin/queue-overview/queue-overview').then((m) => m.QueueOverview),
  canActivate: [authGuard, roleGuard],
  data: { roles: ['Admin'] },
},
  
  {
  path: 'reports',
  loadComponent: () => import('./features/admin/reports/reports/reports').then((m) => m.Reports),
  canActivate: [authGuard, roleGuard],
  data: { roles: ['Admin'] },
},
{
  path: 'workforce',
  loadComponent: () => import('./features/admin/workforce/workforce/workforce').then((m) => m.Workforce),
  canActivate: [authGuard, roleGuard],
  data: { roles: ['Admin'] },
},
{
  path: 'calendar',
  loadComponent: () => import('./features/admin/calendar/calendar/calendar').then((m) => m.Calendar),
  canActivate: [authGuard, roleGuard],
  data: { roles: ['Admin'] },
},
{
  path: 'settings',
  loadComponent: () => import('./features/admin/settings/settings').then((m) => m.Settings),
  canActivate: [authGuard, roleGuard],
  data: { roles: ['Admin'] },
},
{
  path: 'change-password',
  loadComponent: () => import('./features/account/change-password/change-password/change-password').then((m) => m.ChangePassword),
  canActivate: [authGuard],
},
{ path: '**', redirectTo: 'take-ticket', pathMatch: 'full' },
];