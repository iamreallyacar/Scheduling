import { Navigate, Route, Routes } from 'react-router';
import { RequireSession } from './auth/RequireSession';
import { SIGN_IN_PATH } from './auth/signInLocation';
import { SignInPage } from './auth/SignInPage';
import { CalendarPage } from './calendar/CalendarPage';
import { DashboardPage } from './dashboard/DashboardPage';
import { MachinePage } from './machines/MachinePage';
import { MachineRegisterPage } from './machines/MachineRegisterPage';
import { OrderListPage } from './orders/OrderListPage';
import { OrderPage } from './orders/OrderPage';
import { ProductRegisterPage } from './products/ProductRegisterPage';
import { RoutingPage } from './routing/RoutingPage';
import { SchedulePage } from './schedule/SchedulePage';
import { AppShell } from './shell/AppShell';
import { NotFoundPage } from './shell/NotFoundPage';
import { PageFrame } from './shell/PageFrame';

// Routes per module area.
export function App() {
  return (
    <Routes>
      <Route path={SIGN_IN_PATH} element={<SignInPage />} />
      <Route element={<RequireSession />}>
        <Route element={<AppShell />}>
          <Route element={<PageFrame width="standard" />}>
            <Route index element={<Navigate to="/dashboard" replace />} />
            <Route path="/dashboard" element={<DashboardPage />} />
            <Route path="/orders" element={<OrderListPage />} />
            <Route path="/orders/:orderId" element={<OrderPage />} />
            <Route path="/machines" element={<MachineRegisterPage />} />
            <Route path="/machines/:machineId" element={<MachinePage />} />
            <Route path="/calendar" element={<CalendarPage />} />
            <Route path="/products" element={<ProductRegisterPage />} />
            <Route path="/products/:productId/routing" element={<RoutingPage />} />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
          <Route element={<PageFrame width="wide" />}>
            <Route path="/schedule" element={<SchedulePage />} />
          </Route>
        </Route>
      </Route>
    </Routes>
  );
}
