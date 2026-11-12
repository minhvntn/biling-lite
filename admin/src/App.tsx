import { useEffect } from 'react';
import { Navigate, Route, Routes } from 'react-router-dom';
import { DashboardPage } from './pages/DashboardPage';
import { PcsPage } from './pages/PcsPage';
import { SessionHistoryPage } from './pages/SessionHistoryPage';
import { MembersPage } from './pages/MembersPage';
import { SettingsPage } from './pages/SettingsPage';
import { MemberTopupModal } from './components/MemberTopupModal';
import { initPwaInstallListener } from './lib/usePwaInstall';

function App() {
  useEffect(() => {
    initPwaInstallListener();
  }, []);

  return (
    <>
      <Routes>
        <Route path="/" element={<Navigate to="/pcs" replace />} />
        <Route path="/dashboard" element={<DashboardPage />} />
        <Route path="/pcs" element={<PcsPage />} />
        <Route path="/history" element={<SessionHistoryPage />} />
        <Route path="/members" element={<MembersPage />} />
        <Route path="/settings" element={<SettingsPage />} />
        <Route path="*" element={<Navigate to="/pcs" replace />} />
      </Routes>
      <MemberTopupModal />
    </>
  );
}

export default App;
