import { render, screen } from '@testing-library/react';
import type { LotStatus, OrderStatus, ResourceStatus } from '../api/generated';
import { MachineStatusPill } from '../machines/MachineStatusPill';
import { LotStatusPill, OrderStatusText } from '../orders/OrderStatusText';

describe('semantic status pills', () => {
  it.each<[OrderStatus, string]>([
    ['Pending', 'Pending'],
    ['Scheduled', 'Scheduled'],
    ['InProgress', 'In Progress'],
    ['Completed', 'Completed'],
    ['Cancelled', 'Cancelled'],
  ])('renders order status %s with readable label and optional Late badge', (status, label) => {
    const { container, rerender } = render(<OrderStatusText status={status} isLate={false} />);

    expect(screen.getByText(label)).toBeInTheDocument();
    expect(screen.queryByText('Late')).not.toBeInTheDocument();
    expect(container.textContent).toBe(label);

    rerender(<OrderStatusText status={status} isLate />);

    expect(screen.getByText(label)).toBeInTheDocument();
    expect(screen.getByText('Late')).toBeInTheDocument();
    expect(container.textContent).toBe(`${label} Late`);
  });

  it.each<[LotStatus, string]>([
    ['Unscheduled', 'Unscheduled'],
    ['Scheduled', 'Scheduled'],
    ['InProgress', 'In Progress'],
    ['Completed', 'Completed'],
    ['Cancelled', 'Cancelled'],
  ])('renders lot status %s with its readable label', (status, label) => {
    render(<LotStatusPill status={status} />);

    expect(screen.getByText(label)).toBeInTheDocument();
  });

  it.each<[ResourceStatus, string]>([
    ['Down', 'Down'],
    ['Maintenance', 'Maintenance'],
    ['Running', 'Running'],
    ['Idle', 'Idle'],
  ])('renders machine status %s with its readable label', (status, label) => {
    render(<MachineStatusPill status={status} />);

    expect(screen.getByText(label)).toBeInTheDocument();
  });
});
