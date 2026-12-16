import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SchedulerReadAuthorityPage } from '../../src/views/SchedulerReadAuthorityPage';
import * as scheduler from '../../src/views/schedulerReadAuthority';
import * as access from '../../src/views/accessManagement';
import type { VerifiedSecurityUser } from '../../src/views/accessManagement';
import { accessibilityViolations } from './axe';

vi.mock('../../src/views/schedulerReadAuthority', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../src/views/schedulerReadAuthority')>()),
  loadSchedulerReadAuthority: vi.fn(),
  saveSchedulerReadAuthority: vi.fn(),
}));
vi.mock('../../src/views/accessManagement', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../src/views/accessManagement')>()),
  loadSecurityUsers: vi.fn(),
}));

const user = (n: number, extra: Partial<VerifiedSecurityUser> = {}): VerifiedSecurityUser => ({
  userId: `00000000-0000-4000-8000-00000000000${n}`,
  identityName: `User ${n}`,
  isActive: true,
  activeDirectGrantCount: 1,
  ...extra,
});
const users = [user(1), user(2, { identityName: 'Scheduler service' })];

const unset: scheduler.SchedulerReadAuthorityStatus = {
  mode: 'ServicePrincipal',
  servicePrincipalUserId: null,
  servicePrincipalIdentityName: null,
  servicePrincipalIsActive: false,
  source: 'Unset',
  updatedAtUtc: null,
  updatedByUserId: null,
};
const saved: scheduler.SchedulerReadAuthorityStatus = {
  mode: 'ServicePrincipal',
  servicePrincipalUserId: user(2).userId,
  servicePrincipalIdentityName: 'Scheduler service',
  servicePrincipalIsActive: true,
  source: 'Database',
  updatedAtUtc: '2026-10-01T00:00:00Z',
  updatedByUserId: user(1).userId,
};
const gateway: scheduler.SchedulerReadAuthorityStatus = { ...unset, mode: 'Gateway' };

beforeEach(() => {
  vi.mocked(access.loadSecurityUsers).mockResolvedValue(users);
});
afterEach(cleanup);

const ready = async () => {
  await screen.findByText('Scheduler read authority');
};

describe('Scheduler read authority page', () => {
  it('warns when nothing is configured and no scheduled run can read live data', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(unset);
    render(<SchedulerReadAuthorityPage />);
    await ready();
    expect(screen.getByText(/No service principal is set/)).toBeTruthy();
    expect(screen.getByText('Not configured')).toBeTruthy();
  });

  it('shows the Gateway mode note and does not warn about an unset principal', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(gateway);
    render(<SchedulerReadAuthorityPage />);
    await ready();
    expect(screen.getByText('Mode').nextElementSibling?.textContent).toBe('Gateway (default)');
    expect(screen.getByText(/runs scheduled live reads under the Integration Gateway account/)).toBeTruthy();
    expect(screen.queryByText(/No service principal is set/)).toBeNull();
  });

  it('shows the saved principal, its active state and the picker preselected to it', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(saved);
    render(<SchedulerReadAuthorityPage />);
    await ready();
    // Shown as the current principal in the facts list, and again as the selected option.
    expect(screen.getByText('Service principal').nextElementSibling?.textContent).toBe('Scheduler service');
    expect((screen.getByRole('combobox', { name: 'Service principal user' }) as HTMLSelectElement).value).toBe(
      user(2).userId,
    );
    expect(screen.queryByText(/No service principal is set/)).toBeNull();
  });

  it('warns when the saved principal is no longer an active user', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue({ ...saved, servicePrincipalIsActive: false });
    render(<SchedulerReadAuthorityPage />);
    await ready();
    expect(screen.getByText(/no longer an active user/)).toBeTruthy();
  });

  it('Save is disabled until the selection changes, then saves and reports success', async () => {
    const typedUser = userEvent.setup();
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(unset);
    vi.mocked(scheduler.saveSchedulerReadAuthority).mockResolvedValue(saved);
    render(<SchedulerReadAuthorityPage />);
    await ready();
    const save = () => screen.getByRole('button', { name: 'Save' });
    expect(save()).toHaveProperty('disabled', true);
    await typedUser.selectOptions(
      screen.getByRole('combobox', { name: 'Service principal user' }),
      'Scheduler service',
    );
    expect(save()).toHaveProperty('disabled', false);
    await typedUser.click(save());
    await waitFor(() =>
      expect(scheduler.saveSchedulerReadAuthority).toHaveBeenCalledWith(user(2).userId, expect.anything()),
    );
    expect(screen.getByRole('status').textContent).toContain('saved');
  });

  it('clearing the principal saves null and reports it as cleared', async () => {
    const typedUser = userEvent.setup();
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(saved);
    vi.mocked(scheduler.saveSchedulerReadAuthority).mockResolvedValue(unset);
    render(<SchedulerReadAuthorityPage />);
    await ready();
    await typedUser.selectOptions(screen.getByRole('combobox', { name: 'Service principal user' }), 'None');
    await typedUser.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(scheduler.saveSchedulerReadAuthority).toHaveBeenCalledWith(null, expect.anything()));
    expect(screen.getAllByRole('status').some((node) => node.textContent?.includes('cleared'))).toBe(true);
  });

  it('without access it says so and the picker is unavailable', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockRejectedValue(
      new scheduler.SchedulerReadAuthorityError('accessDenied'),
    );
    render(<SchedulerReadAuthorityPage />);
    expect((await screen.findByRole('alert')).textContent).toBeTruthy();
    expect(screen.queryByRole('combobox', { name: 'Service principal user' })).toBeNull();
  });

  it('is accessible', async () => {
    vi.mocked(scheduler.loadSchedulerReadAuthority).mockResolvedValue(saved);
    const { container } = render(<SchedulerReadAuthorityPage />);
    await ready();
    expect(await accessibilityViolations(container)).toEqual([]);
  });
});
