import { useState } from 'react';
import { TopNav } from '../components/TopNav';
import { useWebPush } from '../lib/useWebPush';
import { usePwaInstall } from '../lib/usePwaInstall';

export function SettingsPage() {
  const {
    isSupported: isPushSupported,
    isSubscribed,
    permission,
    isLoading: isPushLoading,
    statusMessage: pushStatusMessage,
    subscribeToPush,
    testPush,
  } = useWebPush();

  const {
    canInstall,
    isInstalled,
    isIos,
    isSecureContext,
    installApp,
  } = usePwaInstall();

  const [installMessage, setInstallMessage] = useState<string | null>(null);

  const handleInstall = async () => {
    setInstallMessage(null);
    const outcome = await installApp();
    if (outcome === 'accepted') {
      setInstallMessage('Đã cài đặt ứng dụng thành công!');
    } else if (outcome === 'dismissed') {
      setInstallMessage('Bạn đã hủy cài đặt. Có thể cài lại bất cứ lúc nào từ đây hoặc menu trình duyệt.');
    }
  };

  return (
    <main className="layout" style={{ maxWidth: '800px', margin: '0 auto' }}>
      <TopNav />

      <section
        className="hero"
        style={{ display: 'flex', flexDirection: 'column', gap: '0.35rem', marginBottom: '0.9rem' }}
      >
        <h1 style={{ margin: 0, fontSize: '1.25rem' }}>Cài đặt</h1>
        <p style={{ margin: 0, fontSize: '0.84rem', color: 'var(--muted)' }}>
          Thiết lập thông báo đẩy và cài đặt ứng dụng Server Admin lên thiết bị
        </p>
      </section>

      <div style={{ display: 'flex', flexDirection: 'column', gap: '0.9rem' }}>
        {/* Card 1: Web Push Notification */}
        <section
          style={{
            background: 'var(--surface)',
            border: '1px solid var(--line)',
            borderRadius: '14px',
            padding: '1.1rem',
            display: 'flex',
            flexDirection: 'column',
            gap: '0.85rem',
          }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: '0.6rem' }}>
            <span style={{ fontSize: '1.35rem', lineHeight: 1 }} aria-hidden="true">
              {isSubscribed ? '🔔' : '🔕'}
            </span>
            <div>
              <h2 style={{ margin: 0, fontSize: '1.02rem', fontWeight: 700 }}>
                Thông báo đẩy (Web Push)
              </h2>
              <p style={{ margin: '0.2rem 0 0', fontSize: '0.82rem', color: 'var(--muted)', lineHeight: 1.4 }}>
                Nhận thông báo và chuông báo ngay cả khi tắt màn hình điện thoại hoặc để ứng dụng chạy ngầm.
              </p>
            </div>
          </div>

          {!isPushSupported ? (
            <div
              style={{
                background: '#fff7ed',
                border: '1px solid #fed7aa',
                color: '#9a3412',
                borderRadius: '10px',
                padding: '0.75rem 0.9rem',
                fontSize: '0.84rem',
                lineHeight: 1.45,
              }}
            >
              <strong>⚠️ Trình duyệt hiện tại chưa hỗ trợ Web Push Notification.</strong>
              <div style={{ marginTop: '0.25rem' }}>
                {isIos
                  ? 'Trên iPhone/iPad, hãy thêm trang web vào màn hình chính trước rồi mở ứng dụng từ biểu tượng ngoài màn hình chính.'
                  : !isSecureContext
                    ? 'Khi truy cập bằng địa chỉ HTTP LAN (không phải HTTPS/localhost), trình duyệt sẽ khóa tính năng Web Push.'
                    : 'Vui lòng thử mở bằng Chrome/Edge/Safari phiên bản mới nhất.'}
              </div>
            </div>
          ) : (
            <>
              <div
                style={{
                  backgroundColor: isSubscribed ? '#f0fdf4' : '#fef2f2',
                  border: `1px solid ${isSubscribed ? '#bbf7d0' : '#fecaca'}`,
                  borderRadius: '10px',
                  padding: '0.7rem 0.9rem',
                  fontSize: '0.86rem',
                  display: 'flex',
                  alignItems: 'center',
                  gap: '0.5rem',
                }}
              >
                <span aria-hidden="true">{isSubscribed ? '✅' : '⚠️'}</span>
                <span style={{ color: isSubscribed ? '#15803d' : '#b91c1c', fontWeight: 600 }}>
                  {isSubscribed
                    ? 'Đã bật thông báo màn hình khóa'
                    : 'Chưa bật thông báo màn hình khóa'}
                </span>
              </div>

              {permission === 'denied' && (
                <div
                  style={{
                    background: '#fef2f2',
                    border: '1px solid #fecaca',
                    color: '#991b1b',
                    borderRadius: '8px',
                    padding: '0.65rem 0.85rem',
                    fontSize: '0.82rem',
                    lineHeight: 1.4,
                  }}
                >
                  Quyền thông báo đang bị chặn trong cài đặt trình duyệt. Hãy mở cài đặt trang web trên trình duyệt, chuyển Thông báo sang Cho phép rồi bấm lại.
                </div>
              )}

              {pushStatusMessage && (
                <div
                  style={{
                    fontSize: '0.82rem',
                    color: '#1d4ed8',
                    backgroundColor: '#eff6ff',
                    border: '1px solid #bfdbfe',
                    padding: '0.6rem 0.85rem',
                    borderRadius: '8px',
                  }}
                >
                  ℹ️ {pushStatusMessage}
                </div>
              )}

              <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.5rem' }}>
                {!isSubscribed ? (
                  <button
                    type="button"
                    onClick={() => void subscribeToPush()}
                    disabled={isPushLoading}
                    style={{
                      backgroundColor: '#16a34a',
                      borderColor: '#16a34a',
                      color: '#ffffff',
                      padding: '0.65rem 1.1rem',
                      fontSize: '0.9rem',
                      flex: '1 1 200px',
                    }}
                  >
                    {isPushLoading ? 'Đang kích hoạt...' : 'Bật thông báo ngay'}
                  </button>
                ) : (
                  <>
                    <button
                      type="button"
                      onClick={() => void testPush()}
                      disabled={isPushLoading}
                      style={{
                        backgroundColor: '#0066cc',
                        borderColor: '#0066cc',
                        color: '#ffffff',
                        padding: '0.65rem 1.1rem',
                        fontSize: '0.9rem',
                        flex: '1 1 220px',
                      }}
                    >
                      {isPushLoading ? 'Đang gửi...' : '📲 Gửi thông báo thử nghiệm (Test)'}
                    </button>
                    <button
                      type="button"
                      onClick={() => void subscribeToPush()}
                      disabled={isPushLoading}
                      className="btn-secondary"
                      style={{
                        padding: '0.65rem 1rem',
                        fontSize: '0.85rem',
                      }}
                    >
                      Đồng bộ lại
                    </button>
                  </>
                )}
              </div>
            </>
          )}
        </section>

        {/* Card 2: PWA Install */}
        <section
          style={{
            background: 'var(--surface)',
            border: '1px solid var(--line)',
            borderRadius: '14px',
            padding: '1.1rem',
            display: 'flex',
            flexDirection: 'column',
            gap: '0.85rem',
          }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: '0.6rem' }}>
            <span style={{ fontSize: '1.35rem', lineHeight: 1 }} aria-hidden="true">
              📲
            </span>
            <div>
              <h2 style={{ margin: 0, fontSize: '1.02rem', fontWeight: 700 }}>
                Cài đặt ứng dụng (Thêm vào màn hình chính)
              </h2>
              <p style={{ margin: '0.2rem 0 0', fontSize: '0.82rem', color: 'var(--muted)', lineHeight: 1.4 }}>
                Thêm Server Admin vào màn hình chính để mở nhanh như ứng dụng riêng biệt và nhận thông báo ổn định hơn.
              </p>
            </div>
          </div>

          {isInstalled ? (
            <div
              style={{
                backgroundColor: '#f0fdf4',
                border: '1px solid #bbf7d0',
                borderRadius: '10px',
                padding: '0.7rem 0.9rem',
                fontSize: '0.86rem',
                display: 'flex',
                alignItems: 'center',
                gap: '0.5rem',
                color: '#15803d',
                fontWeight: 600,
              }}
            >
              <span aria-hidden="true">✅</span>
              <span>Ứng dụng Server Admin đã được cài đặt trên thiết bị này</span>
            </div>
          ) : canInstall ? (
            <div style={{ display: 'flex', flexDirection: 'column', gap: '0.65rem' }}>
              <div
                style={{
                  backgroundColor: '#eff6ff',
                  border: '1px solid #bfdbfe',
                  borderRadius: '10px',
                  padding: '0.7rem 0.9rem',
                  fontSize: '0.86rem',
                  color: '#1e40af',
                  fontWeight: 600,
                }}
              >
                Thiết bị đã sẵn sàng cài đặt ứng dụng Server Admin.
              </div>
              <button
                type="button"
                onClick={() => void handleInstall()}
                style={{
                  backgroundColor: '#1d4ed8',
                  borderColor: '#1d4ed8',
                  color: '#ffffff',
                  padding: '0.65rem 1.1rem',
                  fontSize: '0.92rem',
                }}
              >
                📲 Cài đặt ứng dụng ngay
              </button>
            </div>
          ) : (
            <div
              style={{
                backgroundColor: '#f8fafc',
                border: '1px solid var(--line)',
                borderRadius: '10px',
                padding: '0.75rem 0.9rem',
                fontSize: '0.84rem',
                color: '#334155',
                lineHeight: 1.5,
              }}
            >
              {isIos ? (
                <>
                  <strong>Hướng dẫn cho iPhone / iPad (Safari):</strong> Bấm biểu tượng <strong>Chia sẻ</strong> (hình vuông có mũi tên hướng lên) → chọn <strong>Thêm vào MH chính</strong>.
                </>
              ) : !isSecureContext ? (
                <>
                  <strong>Lưu ý khi truy cập qua mạng LAN (HTTP):</strong> Trình duyệt chỉ bật nút cài đặt tự động khi dùng HTTPS hoặc localhost. Bạn vẫn có thể bấm nút menu (<strong>⋮</strong>) của trình duyệt → chọn <strong>Thêm vào màn hình chính / Cài đặt ứng dụng</strong>.
                </>
              ) : (
                <>
                  Trình duyệt chưa hiển thị hộp thoại cài đặt nhanh (hoặc ứng dụng đã được cài trước đó). Bạn có thể mở menu (<strong>⋮</strong>) ở góc trên trình duyệt → chọn <strong>Cài đặt ứng dụng / Thêm vào màn hình chính</strong>.
                </>
              )}
            </div>
          )}

          {installMessage && (
            <div
              style={{
                fontSize: '0.82rem',
                color: '#1d4ed8',
                backgroundColor: '#eff6ff',
                border: '1px solid #bfdbfe',
                padding: '0.6rem 0.85rem',
                borderRadius: '8px',
              }}
            >
              ℹ️ {installMessage}
            </div>
          )}
        </section>
      </div>
    </main>
  );
}

