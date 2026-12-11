import { lazy, Suspense } from 'react'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router'
import AuthProvider from './auth/AuthProvider.jsx'
import { GuestRoute, ProtectedRoute } from './auth/routes.jsx'
import AppLayout from './components/AppLayout.jsx'
import Overview from './pages/Overview.jsx'
import Clients from './pages/Clients.jsx'
import Invoices from './pages/Invoices.jsx'
import InvoiceEditor from './pages/InvoiceEditor.jsx'
import Payments from './pages/Payments.jsx'
import SignIn from './pages/SignIn.jsx'
import Register from './pages/Register.jsx'
import VerifyEmail from './pages/VerifyEmail.jsx'
import ForgotPassword from './pages/ForgotPassword.jsx'
import ResetPassword from './pages/ResetPassword.jsx'
import JoinTeam from './pages/JoinTeam.jsx'

// Downloaded the first time someone opens them, not with the rest of the app:
// Stripe's libraries only for the payment page, the QR-code library only for Security
const PayPage = lazy(() => import('./pages/PayPage.jsx'))
const Security = lazy(() => import('./pages/Security.jsx'))

export default function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <Routes>
          {/* Signed in: every page sits inside the app shell */}
          <Route element={<ProtectedRoute />}>
            <Route element={<AppLayout />}>
              <Route path="/" element={<Overview />} />
              <Route path="/invoices" element={<Invoices />} />
              <Route path="/invoices/new" element={<InvoiceEditor />} />
              <Route path="/invoices/:id" element={<InvoiceEditor />} />
              <Route path="/clients" element={<Clients />} />
              <Route path="/payments" element={<Payments />} />
              <Route path="/security" element={<Suspense fallback={null}><Security /></Suspense>} />
            </Route>
            {/* Signed in, but outside the app shell: a one-off decision page */}
            <Route path="/join" element={<JoinTeam />} />
          </Route>
          <Route element={<GuestRoute />}>
            <Route path="/sign-in" element={<SignIn />} />
            <Route path="/register" element={<Register />} />
            <Route path="/forgot-password" element={<ForgotPassword />} />
          </Route>
          {/* Public: no sign-in, only a signed link. Outside both guards on purpose. */}
          <Route path="/pay/:token" element={<Suspense fallback={null}><PayPage /></Suspense>} />
          {/* Works signed in or out: the link in the email is the proof */}
          <Route path="/verify-email" element={<VerifyEmail />} />
          <Route path="/reset-password" element={<ResetPassword />} />
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </AuthProvider>
    </BrowserRouter>
  )
}