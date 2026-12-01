import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AccountService } from '../../../../core/services/account-service';

@Component({
  selector: 'app-change-password',
  imports: [FormsModule],
  templateUrl: './change-password.html',
})
export class ChangePassword {
  private accountService = inject(AccountService);

  protected currentPassword = '';
  protected newPassword = '';
  protected confirmPassword = '';
  protected error = signal('');
  protected success = signal('');
  protected saving = signal(false);

  save() {
    this.success.set('');
    if (this.newPassword !== this.confirmPassword) {
      this.error.set('New passwords do not match');
      return;
    }

    this.saving.set(true);
    this.accountService.changePassword(this.currentPassword, this.newPassword).subscribe({
      next: () => {
        this.saving.set(false);
        this.error.set('');
        this.success.set('Password changed');
        this.currentPassword = '';
        this.newPassword = '';
        this.confirmPassword = '';
      },
      error: (err) => {
        this.saving.set(false);
        this.error.set(typeof err.error === 'string' ? err.error : 'Could not change password');
      },
    });
  }
}