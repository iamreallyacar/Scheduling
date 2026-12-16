import type { ReactNode } from 'react';
import { Link } from 'react-router';
import type { OrderSummaryResponse, ResourceViewResponse } from '../api/generated';
import { QueryResult } from '../forms/QueryResult';
import { OrderStatusText } from '../orders/OrderStatusText';
import { useDashboard } from './dashboardQueries';

// What needs the planner's attention, as the server selected and counted it.
// The page picks no order or machine itself.
export function DashboardPage() {
  const dashboard = useDashboard();
  return (
    <section aria-labelledby="dashboard-heading">
      <h1 id="dashboard-heading">Dashboard - Live</h1>
      <QueryResult query={dashboard}>
        {(answer) => (
          <>
            <nav aria-label="Dashboard summary" className="kpi-strip">
              <KpiCard
                to="/orders?late=true"
                value={answer.overdueOrders.length}
                label={answer.overdueOrders.length === 1 ? 'overdue order' : 'overdue orders'}
                tone={answer.overdueOrders.length > 0 ? 'danger' : 'neutral'}
              />
              <KpiCard
                to={`/orders?dueTo=${answer.dueSoonUntil}`}
                value={answer.dueSoonOrders.length}
                label={`due by ${answer.dueSoonUntil}`}
                tone={answer.dueSoonOrders.length > 0 ? 'warning' : 'neutral'}
              />
              <KpiCard
                to="/schedule"
                value={answer.unscheduledLotCount}
                label={answer.unscheduledLotCount === 1 ? 'unscheduled lot' : 'unscheduled lots'}
                tone={answer.unscheduledLotCount > 0 ? 'info' : 'neutral'}
              />
              <KpiCard
                to="/schedule"
                value={answer.conflictedPlacementCount}
                label={answer.conflictedPlacementCount === 1 ? 'conflicted placement' : 'conflicted placements'}
                tone={answer.conflictedPlacementCount > 0 ? 'danger' : 'neutral'}
              />
              <KpiCard
                to="/machines"
                value={answer.downMachines.length}
                label={answer.downMachines.length === 1 ? 'machine down' : 'machines down'}
                tone={answer.downMachines.length > 0 ? 'danger' : 'neutral'}
              />
            </nav>
            <div className="dashboard-sections">
              <DashboardPart heading={`Overdue orders (${String(answer.overdueOrders.length)})`}>
                <OrderTable label="Overdue orders" orders={answer.overdueOrders} emptyText="No overdue orders." />
              </DashboardPart>
              <DashboardPart heading={`Due by ${answer.dueSoonUntil} (${String(answer.dueSoonOrders.length)})`}>
                <OrderTable label={`Orders due by ${answer.dueSoonUntil}`} orders={answer.dueSoonOrders} emptyText={`No orders due by ${answer.dueSoonUntil}.`} />
              </DashboardPart>
              <DashboardPart heading={`Machines down (${String(answer.downMachines.length)})`}>
                <MachineTable machines={answer.downMachines} />
              </DashboardPart>
            </div>
          </>
        )}
      </QueryResult>
    </section>
  );
}

type KpiTone = 'neutral' | 'info' | 'warning' | 'danger';

function KpiCard({ to, value, label, tone }: { to: string; value: number; label: string; tone: KpiTone }) {
  return (
    <Link to={to} className={`kpi-card kpi-${tone}`}>
      <span className="kpi-value">{value}</span>{' '}
      <span className="kpi-label">{label}</span>
    </Link>
  );
}

function DashboardPart({ heading, children }: { heading: string; children: ReactNode }) {
  return (
    <section aria-label={heading} className="section-card">
      <div className="section-card-header">
        <h2>{heading}</h2>
      </div>
      <div className="section-card-body">{children}</div>
    </section>
  );
}

function OrderTable({ label, orders, emptyText }: { label: string; orders: readonly OrderSummaryResponse[]; emptyText: string }) {
  if (orders.length === 0) {
    return <p className="page-message section-empty">{emptyText}</p>;
  }
  return (
    <div className="table-scroll">
      <table aria-label={label}>
        <thead>
          <tr>
            <th scope="col">Order number</th>
            <th scope="col">Customer</th>
            <th scope="col">Product</th>
            <th scope="col">Due date</th>
            <th scope="col">Status</th>
          </tr>
        </thead>
        <tbody>
          {orders.map((order) => (
            <tr key={order.id}>
              <th scope="row">
                <Link to={`/orders/${String(order.id)}`}>{order.orderNo}</Link>
              </th>
              <td>{order.customerName}</td>
              <td>{order.product.code}</td>
              <td>{order.dueDate}</td>
              <td>
                <OrderStatusText status={order.status} isLate={order.isLate} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function MachineTable({ machines }: { machines: readonly ResourceViewResponse[] }) {
  if (machines.length === 0) {
    return <p className="page-message section-empty">No machine is down.</p>;
  }
  return (
    <div className="table-scroll">
      <table aria-label="Machines down">
        <thead>
          <tr>
            <th scope="col">Name</th>
            <th scope="col">Type</th>
          </tr>
        </thead>
        <tbody>
          {machines.map((machine) => (
            <tr key={machine.id}>
              <th scope="row">
                <Link to={`/machines/${String(machine.id)}`}>{machine.name}</Link>
              </th>
              <td>{machine.resourceType.name}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
