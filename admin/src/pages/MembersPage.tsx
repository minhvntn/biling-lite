import { FormEvent, useEffect, useMemo, useRef, useState } from 'react';
import {
  createMember,
  fetchMembers,
  fetchTopupPromoConfig,
  topupMember,
  transferMemberBalance,
  withdrawMemberBalance,
} from '../api/members';
import { TopNav } from '../components/TopNav';
import { MemberItem, TopupPromoConfig } from '../types/member';

const TRANSFER_QUICK_AMOUNTS = [5000, 10000, 20000, 50000, 100000];

const TRANSFER_ERROR_MAP: Record<string, string> = {
  'Khong tim thay hoi vien chuyen tien': 'Không tìm thấy hội viên chuyển tiền',
  'Khong tim thay hoi vien nhan tien': 'Không tìm thấy hội viên nhận tiền',
  'Khong the chuyen tien cho chinh minh': 'Không thể chuyển tiền cho chính mình',
  'Tai khoan hoi vien khong hoat dong': 'Tài khoản hội viên đang tạm khóa, không thể chuyển tiền',
  'So du khong du de chuyen tien': 'Số dư hiện tại không đủ để chuyển tiền',
};

function formatTransferError(error: unknown): string {
  if (!(error instanceof Error)) {
    return 'Chuyển tiền thất bại';
  }
  return TRANSFER_ERROR_MAP[error.message] ?? (error.message || 'Chuyển tiền thất bại');
}

function formatMoney(value: number): string {
  return value.toLocaleString('vi-VN');
}

function formatPromoMinutesText(minutes: number): string {
  if (minutes <= 0) return '0';
  return Number(minutes.toFixed(1)).toString();
}

function formatMemberPromoSummary(playSeconds: number): string {
  const safeSeconds = Math.max(0, Number(playSeconds || 0));
  if (safeSeconds <= 0) {
    return '0.00h';
  }
  const hours = (safeSeconds / 3600).toFixed(2);
  const minutes = Math.round(safeSeconds / 60);
  return `${hours}h (${minutes} phút)`;
}

function calculateTopupPromoPreview(amount: number, promoConfig: TopupPromoConfig | null) {
  if (!promoConfig?.enabled || promoConfig.tiers.length === 0 || !Number.isFinite(amount) || amount <= 0) {
    return { bonusAmount: 0, bonusRate: 0, bonusMinutes: 0 };
  }

  const matchedTier = [...promoConfig.tiers]
    .filter((tier) => amount >= tier.minAmount)
    .sort((a, b) => b.minAmount - a.minAmount)[0];

  if (!matchedTier) {
    return { bonusAmount: 0, bonusRate: 0, bonusMinutes: 0 };
  }

  const bonusAmount = Math.round(amount * (matchedTier.bonusRate / 100) * 100) / 100;
  const bonusMinutes = promoConfig.ratePerHour > 0 ? (bonusAmount / promoConfig.ratePerHour) * 60 : 0;
  return { bonusAmount, bonusRate: matchedTier.bonusRate, bonusMinutes };
}

export function MembersPage() {
  const [members, setMembers] = useState<MemberItem[]>([]);
  const [selectedMemberId, setSelectedMemberId] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [showCreateModal, setShowCreateModal] = useState(false);
  const [showDetailModal, setShowDetailModal] = useState(false);
  const [isMounted, setIsMounted] = useState(false);

  const [newUsername, setNewUsername] = useState('');
  const [newFullName, setNewFullName] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [newPhone, setNewPhone] = useState('');
  const [newIdentityNumber, setNewIdentityNumber] = useState('');
  const [newReferredByCode, setNewReferredByCode] = useState('');

  const [topupAmount, setTopupAmount] = useState('50000');
  const [topupPending, setTopupPending] = useState(false);
  const [topupPromoConfig, setTopupPromoConfig] = useState<TopupPromoConfig | null>(null);
  const promoConfigLoadedRef = useRef(false);
  const [withdrawAmount, setWithdrawAmount] = useState('');
  const detailModalBodyRef = useRef<HTMLDivElement | null>(null);
  const [transferOptions, setTransferOptions] = useState<MemberItem[]>([]);
  const [transferTargetSearch, setTransferTargetSearch] = useState('');
  const [transferTargetUsername, setTransferTargetUsername] = useState('');
  const [transferAmount, setTransferAmount] = useState('');
  const [transferPending, setTransferPending] = useState(false);

  const [enablePagination, setEnablePagination] = useState<boolean>(() => {
    try {
      return localStorage.getItem('admin.members.pagination') === 'true';
    } catch {
      return false;
    }
  });
  const [currentPage, setCurrentPage] = useState(1);
  const itemsPerPage = 10;

  const displayedMembers = useMemo(() => {
    if (!enablePagination) {
      return members;
    }
    const startIndex = (currentPage - 1) * itemsPerPage;
    return members.slice(startIndex, startIndex + itemsPerPage);
  }, [members, currentPage, enablePagination]);

  const handleTogglePagination = (checked: boolean) => {
    setEnablePagination(checked);
    setCurrentPage(1);
    try {
      localStorage.setItem('admin.members.pagination', String(checked));
    } catch {
      // Ignore storage error
    }
  };

  const totalPages = useMemo(() => {
    return Math.ceil(members.length / itemsPerPage) || 1;
  }, [members]);

  const selectedMember = useMemo(
    () => members.find((member) => member.id === selectedMemberId) ?? null,
    [members, selectedMemberId],
  );

  const transferRecipientCandidates = useMemo(() => {
    const pool = transferOptions.length > 0 ? transferOptions : members;
    const keyword = transferTargetSearch.trim().toLowerCase();

    return pool
      .filter((item) => item.id !== selectedMemberId && item.isActive)
      .filter((item) => {
        if (!keyword) {
          return true;
        }
        return (
          item.username.toLowerCase().includes(keyword) ||
          item.fullName.toLowerCase().includes(keyword) ||
          (item.phone?.toLowerCase().includes(keyword) ?? false)
        );
      })
      .sort((a, b) => a.username.localeCompare(b.username, undefined, { sensitivity: 'base' }));
  }, [transferOptions, members, selectedMemberId, transferTargetSearch]);

  const transferNumericAmount = Number(transferAmount);
  const allTransferBalanceValue = selectedMember
    ? String(Number(selectedMember.balance.toFixed(2)))
    : '';
  const isTransferBalanceInsufficient = Boolean(
    selectedMember &&
    Number.isFinite(transferNumericAmount) &&
    transferNumericAmount > selectedMember.balance,
  );
  const canSubmitTransfer = Boolean(
    selectedMember &&
    selectedMember.isActive &&
    !transferPending &&
    transferTargetUsername &&
    Number.isFinite(transferNumericAmount) &&
    transferNumericAmount >= 1000 &&
    transferNumericAmount <= selectedMember.balance,
  );

  const topupPromoPreview = useMemo(
    () => calculateTopupPromoPreview(Number(topupAmount), topupPromoConfig),
    [topupAmount, topupPromoConfig],
  );

  const openMemberDetail = (memberId: string) => {
    setMessage(null);
    setError(null);
    setTransferTargetSearch('');
    setTransferTargetUsername('');
    setTransferAmount('');
    setSelectedMemberId(memberId);
    setShowDetailModal(true);
  };

  const loadMembers = async (searchKeyword?: string) => {
    setLoading(true);
    setError(null);

    try {
      const response = await fetchMembers(searchKeyword);
      setMembers(response.items);

      const nextSelectedId =
        response.items.find((item) => item.id === selectedMemberId)?.id ??
        response.items[0]?.id ??
        null;

      setSelectedMemberId(nextSelectedId);
    } catch (loadError) {
      setError(loadError instanceof Error ? loadError.message : 'Tải dữ liệu thất bại');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    setCurrentPage(1);
    if (!isMounted) {
      setIsMounted(true);
      void loadMembers(search);
      return;
    }

    const delayDebounceFn = setTimeout(() => {
      void loadMembers(search);
    }, 250);

    return () => clearTimeout(delayDebounceFn);
  }, [search]);

  useEffect(() => {
    if (currentPage > totalPages) {
      setCurrentPage(totalPages);
    }
  }, [members, totalPages, currentPage]);

  useEffect(() => {
    if (!showDetailModal) {
      return;
    }

    if (!search.trim()) {
      setTransferOptions(members);
      return;
    }

    let cancelled = false;
    void fetchMembers()
      .then((res) => {
        if (!cancelled) {
          setTransferOptions(res.items);
        }
      })
      .catch(() => {
        // Fallback silently to loaded members list
      });

    return () => {
      cancelled = true;
    };
  }, [showDetailModal, search, members]);

  useEffect(() => {
    if (!showDetailModal && promoConfigLoadedRef.current) {
      return;
    }

    let cancelled = false;
    void fetchTopupPromoConfig()
      .then((config) => {
        if (!cancelled) {
          promoConfigLoadedRef.current = true;
          setTopupPromoConfig(config);
        }
      })
      .catch(() => {
        // Ignore promo config load failures; backend still enforces configured promos on submit
      });

    return () => {
      cancelled = true;
    };
  }, [showDetailModal]);

  const handleCreateMember = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setMessage(null);
    setError(null);

    try {
      await createMember({
        username: newUsername,
        fullName: newFullName,
        password: newPassword,
        phone: newPhone.trim() || undefined,
        identityNumber: newIdentityNumber.trim() || undefined,
        referredByCode: newReferredByCode.trim() || undefined,
      });

      setMessage('Tạo hội viên thành công');
      setNewUsername('');
      setNewFullName('');
      setNewPassword('');
      setNewPhone('');
      setNewIdentityNumber('');
      setNewReferredByCode('');
      setShowCreateModal(false);
      await loadMembers(search);
    } catch (createError) {
      setError(createError instanceof Error ? createError.message : 'Tạo hội viên thất bại');
    }
  };

  const handleTopup = async () => {
    if (!selectedMemberId || topupPending) {
      return;
    }

    const amount = Number(topupAmount);
    if (!Number.isFinite(amount) || amount <= 0) {
      setError('Số tiền nạp phải lớn hơn 0 đ');
      return;
    }

    setMessage(null);
    setError(null);
    setTopupPending(true);

    try {
      const response = await topupMember(selectedMemberId, {
        amount,
        createdBy: 'admin.web',
        ratePerHour: topupPromoConfig?.ratePerHour,
      });

      if (response.member) {
        setMembers((prev) =>
          prev.map((item) => (item.id === response.member.id ? { ...item, ...response.member } : item)),
        );
      }

      const bonusSeconds = Number(response.transaction?.playSecondsDelta || 0);
      if (bonusSeconds > 0) {
        const bonusMinutesText = formatPromoMinutesText(bonusSeconds / 60);
        setMessage(`Nạp ${formatMoney(amount)} đ thành công (+${bonusMinutesText} phút vào TK KM)`);
      } else {
        setMessage(`Nạp ${formatMoney(amount)} đ thành công`);
      }

      await loadMembers(search);
    } catch (topupError) {
      setError(topupError instanceof Error ? topupError.message : 'Nạp tiền thất bại');
    } finally {
      setTopupPending(false);
    }
  };

  const handleWithdraw = async () => {
    if (!selectedMemberId || !withdrawAmount) {
      return;
    }

    setMessage(null);
    setError(null);

    try {
      await withdrawMemberBalance(selectedMemberId, {
        amount: Number(withdrawAmount),
        note: 'Trừ tiền qua Web Admin',
      });

      setMessage('Trừ tiền thành công');
      setWithdrawAmount('');
      await loadMembers(search);
    } catch (withdrawError) {
      setError(withdrawError instanceof Error ? withdrawError.message : 'Trừ tiền thất bại');
    }
  };

  const handleTransfer = async () => {
    if (!selectedMember || transferPending) {
      return;
    }

    const recipient = transferTargetUsername.trim().toUpperCase();
    const amount = Number(transferAmount);

    if (!selectedMember.isActive) {
      setError('Tài khoản hội viên đang tạm khóa, không thể chuyển tiền');
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      return;
    }

    if (!recipient) {
      setError('Vui lòng chọn hội viên nhận tiền');
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      return;
    }

    if (recipient === selectedMember.username.trim().toUpperCase()) {
      setError('Không thể chuyển tiền cho chính mình');
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      return;
    }

    if (!Number.isFinite(amount) || amount < 1000) {
      setError('Số tiền chuyển tối thiểu là 1.000 đ');
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      return;
    }

    if (amount > selectedMember.balance) {
      setError(`Số dư không đủ để chuyển (hiện có ${formatMoney(selectedMember.balance)} đ)`);
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      return;
    }

    setMessage(null);
    setError(null);
    setTransferPending(true);

    try {
      const response = await transferMemberBalance(selectedMember.id, {
        targetUsername: recipient,
        amount,
        createdBy: 'admin.web',
      });

      const applyUpdatedMembers = (list: MemberItem[]) =>
        list.map((item) => {
          if (item.id === response.sourceMember.id) {
            return { ...item, ...response.sourceMember };
          }
          if (item.id === response.targetMember.id) {
            return { ...item, ...response.targetMember };
          }
          return item;
        });

      setMembers(applyUpdatedMembers);
      setTransferOptions(applyUpdatedMembers);
      setTransferTargetSearch('');
      setTransferTargetUsername('');
      setTransferAmount('');
      setMessage(
        `Đã chuyển ${formatMoney(response.amount)} đ từ ${response.sourceMember.username} sang ${response.targetMember.username}`,
      );
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
      await loadMembers(search);
    } catch (transferError) {
      setError(formatTransferError(transferError));
      detailModalBodyRef.current?.scrollTo({ top: 0, behavior: 'smooth' });
    } finally {
      setTransferPending(false);
    }
  };

  return (
    <main className="layout members-layout">
      <TopNav />

      {/* Hero / Header Row */}
      <section className="hero" style={{ display: 'flex', flexDirection: 'column', gap: '0.4rem', marginBottom: '0.75rem' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', width: '100%', flexWrap: 'wrap', gap: '0.5rem' }}>
          <h1 style={{ margin: 0, fontSize: '1.25rem' }}>Hội viên</h1>
          <div style={{ display: 'flex', gap: '0.4rem', alignItems: 'center' }}>
            <button
              onClick={() => {
                setError(null);
                setMessage(null);
                setShowCreateModal(true);
              }}
              style={{
                background: '#0066cc',
                color: '#fff',
                padding: '0.4rem 0.8rem',
                borderRadius: '6px',
                fontWeight: 600,
                cursor: 'pointer',
                border: 'none',
                fontSize: '0.8rem',
                display: 'flex',
                alignItems: 'center',
                gap: '0.25rem',
                boxShadow: '0 2px 4px rgba(0,102,204,0.15)'
              }}
            >
              <span style={{ fontSize: '1rem', fontWeight: 'bold', lineHeight: 0.9 }}>+</span> Thêm hội viên
            </button>
          </div>
        </div>
      </section>

      {message && <p className="info" style={{ color: '#155724', background: '#d4edda', border: '1px solid #c3e6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', marginBottom: '0.6rem', fontSize: '0.8rem' }}>{message}</p>}
      {error && <p className="error" style={{ color: '#721c24', background: '#f8d7da', border: '1px solid #f5c6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', marginBottom: '0.6rem', fontSize: '0.8rem' }}>{error}</p>}

      {/* Auto Search Bar - Compact style */}
      <div style={{ display: 'flex', gap: '0.4rem', marginBottom: '0.6rem', alignItems: 'center', flexWrap: 'wrap' }}>
        <input
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          placeholder="Tìm tên"
          type="search"
          style={{
            flex: 1,
            minWidth: '160px',
            padding: '0.45rem 0.65rem',
            borderRadius: '6px',
            border: '1px solid var(--line)',
            background: 'var(--surface)',
            color: 'var(--text)',
            fontSize: '0.85rem'
          }}
        />
        {search && (
          <button
            onClick={() => setSearch('')}
            disabled={loading}
            style={{
              padding: '0.45rem 0.85rem',
              borderRadius: '6px',
              background: 'var(--surface-2)',
              border: '1px solid var(--line)',
              color: 'var(--text)',
              fontWeight: 600,
              cursor: 'pointer',
              fontSize: '0.8rem',
              whiteSpace: 'nowrap'
            }}
          >
            Làm mới
          </button>
        )}
        <label
          style={{
            display: 'inline-flex',
            alignItems: 'center',
            gap: '0.4rem',
            padding: '0.42rem 0.65rem',
            borderRadius: '6px',
            border: `1px solid ${enablePagination ? '#0066cc' : 'var(--line)'}`,
            background: enablePagination ? '#eff6ff' : 'var(--surface)',
            color: enablePagination ? '#0066cc' : 'var(--text)',
            fontSize: '0.78rem',
            fontWeight: 600,
            cursor: 'pointer',
            whiteSpace: 'nowrap',
            userSelect: 'none',
          }}
          title="Bật hoặc tắt phân trang danh sách hội viên"
        >
          <input
            type="checkbox"
            checked={enablePagination}
            onChange={(event) => handleTogglePagination(event.target.checked)}
            style={{
              margin: 0,
              width: '15px',
              height: '15px',
              accentColor: '#0066cc',
              cursor: 'pointer',
            }}
          />
          <span>Phân trang</span>
        </label>
      </div>

      {/* Compact Member Table */}
      <section className="members-table-section">
        <div className="members-table-card">
          <div className="members-table-scroll">
            <table className="members-table">
              <thead>
                <tr>
                  <th style={{ padding: '0.5rem 0.4rem', textAlign: 'left', fontWeight: 600, color: 'var(--text)' }}>Username</th>
                  <th style={{ padding: '0.5rem 0.4rem', textAlign: 'left', fontWeight: 600, color: 'var(--text)', width: '25%' }}>Số dư</th>
                  <th style={{ padding: '0.5rem 0.4rem', textAlign: 'left', fontWeight: 600, color: 'var(--text)', width: '23%' }}>Giờ chơi KM</th>
                  <th style={{ padding: '0.5rem 0.2rem', textAlign: 'center', width: '38px' }} aria-label="Thao tác" />
                </tr>
              </thead>
              <tbody>
                {displayedMembers.map((member) => (
                  <tr
                    key={member.id}
                    onClick={() => openMemberDetail(member.id)}
                    style={{
                      cursor: 'pointer',
                      background: selectedMemberId === member.id ? 'var(--surface-2)' : 'transparent'
                    }}
                  >
                    <td style={{ padding: '0.5rem 0.4rem', fontWeight: 600, whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                      {member.username}
                    </td>
                    <td style={{ padding: '0.5rem 0.4rem', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                      {formatMoney(member.balance)} đ
                    </td>
                    <td style={{ padding: '0.5rem 0.4rem', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis', color: '#10B981', fontWeight: 600 }}>
                      {(Number(member.playSeconds || 0) / 3600).toFixed(2)}h
                    </td>
                    <td style={{ padding: '0.35rem 0.2rem', textAlign: 'center' }}>
                      <button
                        type="button"
                        title={`Chi tiết ${member.username}`}
                        aria-label={`Chọn ${member.username}`}
                        onClick={(e) => {
                          e.stopPropagation();
                          openMemberDetail(member.id);
                        }}
                        style={{
                          background: selectedMemberId === member.id ? '#0066cc' : 'var(--surface-2)',
                          color: selectedMemberId === member.id ? '#fff' : 'var(--text)',
                          width: '26px',
                          height: '26px',
                          padding: 0,
                          borderRadius: '6px',
                          border: `1px solid ${selectedMemberId === member.id ? '#0066cc' : 'var(--line)'}`,
                          cursor: 'pointer',
                          display: 'inline-flex',
                          alignItems: 'center',
                          justifyContent: 'center',
                          verticalAlign: 'middle'
                        }}
                      >
                        <svg
                          width="14"
                          height="14"
                          viewBox="0 0 24 24"
                          fill="none"
                          stroke="currentColor"
                          strokeWidth="2.2"
                          strokeLinecap="round"
                          strokeLinejoin="round"
                          aria-hidden="true"
                        >
                          <polyline points="9 18 15 12 9 6" />
                        </svg>
                      </button>
                    </td>
                  </tr>
                ))}
                {!loading && members.length === 0 && (
                  <tr>
                    <td colSpan={4} style={{ textAlign: 'center', padding: '1.5rem', color: 'var(--muted)' }}>
                      Chưa có hội viên nào
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>

          {/* Pagination Controls */}
          {enablePagination && totalPages > 1 && (
            <div style={{
              flexShrink: 0,
              display: 'flex',
              justifyContent: 'space-between',
              alignItems: 'center',
              padding: '0.5rem 0.75rem',
              borderTop: '1px solid var(--line)',
              background: 'var(--surface-2)',
              fontSize: '0.8rem',
              userSelect: 'none'
            }}>
              <button
                type="button"
                onClick={() => setCurrentPage(prev => Math.max(prev - 1, 1))}
                disabled={currentPage === 1}
                style={{
                  padding: '0.25rem 0.5rem',
                  borderRadius: '4px',
                  border: '1px solid var(--line)',
                  background: currentPage === 1 ? 'var(--surface)' : 'var(--surface-3, #fff)',
                  color: currentPage === 1 ? 'var(--muted)' : 'var(--text)',
                  cursor: currentPage === 1 ? 'default' : 'pointer',
                  opacity: currentPage === 1 ? 0.5 : 1,
                  fontWeight: 600,
                  fontSize: '0.75rem'
                }}
              >
                Trước
              </button>
              <span style={{ color: 'var(--muted)', fontSize: '0.75rem' }}>
                Trang <strong>{currentPage}</strong> / {totalPages} (Tổng {members.length})
              </span>
              <button
                type="button"
                onClick={() => setCurrentPage(prev => Math.min(prev + 1, totalPages))}
                disabled={currentPage === totalPages}
                style={{
                  padding: '0.25rem 0.5rem',
                  borderRadius: '4px',
                  border: '1px solid var(--line)',
                  background: currentPage === totalPages ? 'var(--surface)' : 'var(--surface-3, #fff)',
                  color: currentPage === totalPages ? 'var(--muted)' : 'var(--text)',
                  cursor: currentPage === totalPages ? 'default' : 'pointer',
                  opacity: currentPage === totalPages ? 0.5 : 1,
                  fontWeight: 600,
                  fontSize: '0.75rem'
                }}
              >
                Sau
              </button>
            </div>
          )}
        </div>
      </section>

      {/* Popup / Modal: Thêm hội viên */}
      {showCreateModal && (
        <div className="modal-backdrop" onClick={() => setShowCreateModal(false)}>
          <div className="modal-box" style={{ maxWidth: '400px' }} onClick={(e) => e.stopPropagation()}>
            <div className="modal-header" style={{ padding: '0.75rem 1rem' }}>
              <h2 style={{ margin: 0, fontSize: '1.05rem' }}>Thêm hội viên mới</h2>
              <button
                className="modal-close-btn"
                onClick={() => setShowCreateModal(false)}
                style={{ cursor: 'pointer', border: 'none', background: 'transparent', fontSize: '1.3rem', color: 'var(--muted)' }}
              >
                ×
              </button>
            </div>
            <form onSubmit={handleCreateMember}>
              <div className="modal-body" style={{ display: 'flex', flexDirection: 'column', gap: '0.65rem', padding: '1rem' }}>
                {message && <p className="info" style={{ color: '#155724', background: '#d4edda', border: '1px solid #c3e6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', margin: 0, fontSize: '0.8rem' }}>{message}</p>}
                {error && <p className="error" style={{ color: '#721c24', background: '#f8d7da', border: '1px solid #f5c6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', margin: 0, fontSize: '0.8rem' }}>{error}</p>}
                <div className="form-group">
                  <label htmlFor="modal-username" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Tên đăng nhập *</label>
                  <input
                    id="modal-username"
                    value={newUsername}
                    onChange={(event) => setNewUsername(event.target.value)}
                    placeholder="Nhập tên đăng nhập..."
                    required
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="modal-fullname" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Họ tên</label>
                  <input
                    id="modal-fullname"
                    value={newFullName}
                    onChange={(event) => setNewFullName(event.target.value)}
                    placeholder="Nhập họ và tên (tùy chọn)..."
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="modal-password" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Mật khẩu *</label>
                  <input
                    id="modal-password"
                    type="password"
                    value={newPassword}
                    onChange={(event) => setNewPassword(event.target.value)}
                    placeholder="Nhập mật khẩu..."
                    required
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="modal-phone" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Số điện thoại</label>
                  <input
                    id="modal-phone"
                    value={newPhone}
                    onChange={(event) => setNewPhone(event.target.value)}
                    placeholder="Nhập số điện thoại (tùy chọn)..."
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="modal-identity" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Số CCCD/CMND</label>
                  <input
                    id="modal-identity"
                    value={newIdentityNumber}
                    onChange={(event) => setNewIdentityNumber(event.target.value)}
                    placeholder="Nhập số CCCD/CMND (tùy chọn)..."
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                  />
                </div>
                <div className="form-group">
                  <label htmlFor="modal-referral" style={{ fontSize: '0.78rem', marginBottom: '0.2rem' }}>Mã giới thiệu (Nếu có)</label>
                  <input
                    id="modal-referral"
                    value={newReferredByCode}
                    onChange={(event) => setNewReferredByCode(event.target.value)}
                    placeholder="Nhập mã giới thiệu (tùy chọn)..."
                    style={{ padding: '0.45rem 0.6rem', fontSize: '0.82rem' }}
                    maxLength={10}
                  />
                </div>
              </div>
              <div className="modal-footer" style={{ padding: '0.65rem 1rem', display: 'flex', justifyContent: 'flex-end', gap: '0.4rem', background: 'var(--surface-2)', borderTop: '1px solid var(--line)' }}>
                <button
                  type="button"
                  className="btn-secondary"
                  onClick={() => setShowCreateModal(false)}
                  style={{ padding: '0.35rem 0.85rem', borderRadius: '5px', cursor: 'pointer', border: '1px solid var(--line)', background: 'var(--surface)', color: 'var(--text)', fontSize: '0.8rem' }}
                >
                  Hủy
                </button>
                <button
                  type="submit"
                  style={{
                    padding: '0.35rem 1rem',
                    borderRadius: '5px',
                    cursor: 'pointer',
                    border: 'none',
                    background: '#0066cc',
                    color: '#fff',
                    fontWeight: 600,
                    fontSize: '0.8rem'
                  }}
                >
                  Tạo hội viên
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* Popup / Modal: Chi tiết hội viên */}
      {showDetailModal && selectedMember && (
        <div className="modal-backdrop" onClick={() => setShowDetailModal(false)}>
          <div className="modal-box" style={{ maxWidth: '400px' }} onClick={(e) => e.stopPropagation()}>
            <div className="modal-header" style={{ padding: '0.75rem 1rem' }}>
              <h2 style={{ margin: 0, fontSize: '1.05rem' }}>Chi tiết hội viên</h2>
              <button
                className="modal-close-btn"
                onClick={() => setShowDetailModal(false)}
                style={{ cursor: 'pointer', border: 'none', background: 'transparent', fontSize: '1.3rem', color: 'var(--muted)' }}
              >
                ×
              </button>
            </div>
            <div ref={detailModalBodyRef} className="modal-body" style={{ display: 'flex', flexDirection: 'column', gap: '1rem', padding: '1rem', overflowY: 'auto', maxHeight: '70vh' }}>
              {message && <p className="info" style={{ color: '#155724', background: '#d4edda', border: '1px solid #c3e6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', margin: 0, fontSize: '0.8rem' }}>{message}</p>}
              {error && <p className="error" style={{ color: '#721c24', background: '#f8d7da', border: '1px solid #f5c6cb', padding: '0.5rem 0.75rem', borderRadius: '6px', margin: 0, fontSize: '0.8rem' }}>{error}</p>}

              <div>
                <div style={{ display: 'flex', flexDirection: 'column', gap: '0.35rem', fontSize: '0.82rem' }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between' }}>
                    <span style={{ color: 'var(--muted)' }}>Tên đăng nhập:</span>
                    <strong style={{ color: 'var(--text)' }}>{selectedMember.username}</strong>
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between' }}>
                    <span style={{ color: 'var(--muted)' }}>Trạng thái:</span>
                    <span style={{
                      color: selectedMember.isActive ? '#12b76a' : '#f04438',
                      fontWeight: 600
                    }}>
                      {selectedMember.isActive ? 'Hoạt động' : 'Tạm khóa'}
                    </span>
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between', borderTop: '1px dashed var(--line)', paddingTop: '0.4rem', marginTop: '0.2rem' }}>
                    <span style={{ color: 'var(--muted)' }}>Tổng nạp:</span>
                    <strong style={{ color: '#12b76a' }}>{formatMoney(selectedMember.totalTopup || 0)} đ</strong>
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between' }}>
                    <span style={{ color: 'var(--muted)' }}>Đăng nhập gần nhất:</span>
                    <span style={{ color: 'var(--text)' }}>
                      {selectedMember.lastLoginAt ? new Date(selectedMember.lastLoginAt).toLocaleString('vi-VN') : 'Chưa có'}
                    </span>
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between', borderTop: '1px solid var(--line)', paddingTop: '0.4rem', marginTop: '0.2rem' }}>
                    <span style={{ color: 'var(--muted)' }}>Số dư tài khoản:</span>
                    <strong style={{ color: '#0066cc', fontSize: '0.95rem' }}>{formatMoney(selectedMember.balance)} đ</strong>
                  </div>
                  <div style={{ display: 'flex', justifyContent: 'space-between' }}>
                    <span style={{ color: 'var(--muted)' }}>Giờ chơi KM:</span>
                    <strong style={{ color: '#10B981', fontSize: '0.9rem' }}>
                      {formatMemberPromoSummary(selectedMember.playSeconds)}
                    </strong>
                  </div>
                </div>
              </div>

              {/* Form Nạp tiền */}
              <div style={{ borderTop: '1px solid var(--line)', paddingTop: '0.75rem' }}>
                <h4 style={{ margin: '0 0 0.4rem 0', fontSize: '0.85rem' }}>Nạp tiền tài khoản</h4>
                <div style={{ display: 'flex', gap: '0.3rem' }}>
                  <input
                    type="number"
                    min={1000}
                    step={1000}
                    value={topupAmount}
                    onChange={(event) => setTopupAmount(event.target.value)}
                    placeholder="Số tiền nạp"
                    style={{
                      flex: 1,
                      padding: '0.4rem 0.5rem',
                      borderRadius: '5px',
                      border: '1px solid var(--line)',
                      background: 'var(--surface)',
                      color: 'var(--text)',
                      fontSize: '0.8rem'
                    }}
                  />
                  <button
                    type="button"
                    onClick={() => void handleTopup()}
                    disabled={topupPending || Number(topupAmount) <= 0}
                    style={{
                      background: topupPending || Number(topupAmount) <= 0 ? 'var(--surface-3)' : '#12b76a',
                      color: topupPending || Number(topupAmount) <= 0 ? 'var(--muted)' : '#fff',
                      border: 'none',
                      padding: '0.4rem 0.8rem',
                      borderRadius: '5px',
                      fontWeight: 600,
                      cursor: topupPending || Number(topupAmount) <= 0 ? 'not-allowed' : 'pointer',
                      fontSize: '0.8rem'
                    }}
                  >
                    {topupPending ? 'Đang nạp...' : 'Nạp tiền'}
                  </button>
                </div>
                {topupPromoPreview.bonusAmount > 0 && (
                  <div
                    style={{
                      marginTop: '0.45rem',
                      padding: '0.35rem 0.55rem',
                      borderRadius: '6px',
                      background: '#dcfce7',
                      border: '1px solid #86efac',
                      color: '#15803d',
                      fontSize: '0.76rem',
                      fontWeight: 600,
                    }}
                  >
                    + Khuyến mãi ({topupPromoPreview.bonusRate}%): {formatMoney(topupPromoPreview.bonusAmount)} đ
                    {topupPromoPreview.bonusMinutes > 0
                      ? ` (~${formatPromoMinutesText(topupPromoPreview.bonusMinutes)} phút vào TK KM)`
                      : ' (vào TK KM)'}
                  </div>
                )}
                {topupPromoConfig?.enabled && topupPromoConfig.tiers.length > 0 && topupPromoPreview.bonusAmount === 0 && (
                  <div style={{ marginTop: '0.35rem', fontSize: '0.72rem', color: 'var(--muted)' }}>
                    Nạp từ {formatMoney(topupPromoConfig.tiers[0].minAmount)} đ để nhận khuyến mãi {topupPromoConfig.tiers[0].bonusRate}% vào TK KM
                  </div>
                )}
                {/* Actions chọn nhanh */}
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.35rem', marginTop: '0.5rem' }}>
                  {[1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000, 20000, 30000, 50000, 100000].map((val) => (
                    <button
                      type="button"
                      key={val}
                      onClick={() => setTopupAmount(String(val))}
                      style={{
                        padding: '0.25rem 0.45rem',
                        borderRadius: '4px',
                        border: '1px solid var(--line)',
                        background: topupAmount === String(val) ? '#12b76a' : 'var(--surface-2)',
                        color: topupAmount === String(val) ? '#fff' : 'var(--text)',
                        fontSize: '0.72rem',
                        fontWeight: 600,
                        cursor: 'pointer'
                      }}
                    >
                      {val.toLocaleString('vi-VN')}
                    </button>
                  ))}
                </div>
              </div>

              {/* Form Trừ tiền */}
              <div style={{ borderTop: '1px solid var(--line)', paddingTop: '0.75rem' }}>
                <h4 style={{ margin: '0 0 0.4rem 0', fontSize: '0.85rem' }}>Trừ tiền tài khoản</h4>
                <div style={{ display: 'flex', gap: '0.3rem' }}>
                  <input
                    type="number"
                    min={1000}
                    step={1000}
                    value={withdrawAmount}
                    onChange={(event) => setWithdrawAmount(event.target.value)}
                    placeholder="Số tiền trừ"
                    style={{
                      flex: 1,
                      padding: '0.4rem 0.5rem',
                      borderRadius: '5px',
                      border: '1px solid var(--line)',
                      background: 'var(--surface)',
                      color: 'var(--text)',
                      fontSize: '0.8rem'
                    }}
                  />
                  <button
                    onClick={() => void handleWithdraw()}
                    disabled={!withdrawAmount}
                    style={{
                      background: withdrawAmount ? '#f04438' : 'var(--surface-3)',
                      color: withdrawAmount ? '#fff' : 'var(--muted)',
                      border: 'none',
                      padding: '0.4rem 0.8rem',
                      borderRadius: '5px',
                      fontWeight: 600,
                      cursor: withdrawAmount ? 'pointer' : 'not-allowed',
                      fontSize: '0.8rem'
                    }}
                  >
                    Trừ tiền
                  </button>
                </div>
                {/* Actions chọn nhanh trừ tiền */}
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.35rem', marginTop: '0.5rem' }}>
                  {[1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000, 10000, 20000].map((val) => (
                    <button
                      key={val}
                      onClick={() => setWithdrawAmount(String(val))}
                      style={{
                        padding: '0.25rem 0.45rem',
                        borderRadius: '4px',
                        border: '1px solid var(--line)',
                        background: withdrawAmount === String(val) ? '#f04438' : 'var(--surface-2)',
                        color: withdrawAmount === String(val) ? '#fff' : 'var(--text)',
                        fontSize: '0.72rem',
                        fontWeight: 600,
                        cursor: 'pointer'
                      }}
                    >
                      {val.toLocaleString('vi-VN')}
                    </button>
                  ))}
                </div>
              </div>

              {/* Form Chuyển tiền cho hội viên khác */}
              <div style={{ borderTop: '1px solid var(--line)', paddingTop: '0.75rem' }}>
                <h4 style={{ margin: '0 0 0.45rem 0', fontSize: '0.85rem' }}>Chuyển tiền cho hội viên khác</h4>
                <div style={{ display: 'flex', flexDirection: 'column', gap: '0.4rem' }}>
                  <input
                    type="search"
                    value={transferTargetSearch}
                    onChange={(event) => {
                      const nextSearch = event.target.value;
                      setTransferTargetSearch(nextSearch);
                      const normalized = nextSearch.trim().toUpperCase();
                      if (normalized) {
                        const pool = transferOptions.length > 0 ? transferOptions : members;
                        const exact = pool.find(
                          (item) =>
                            item.id !== selectedMember.id &&
                            item.isActive &&
                            item.username.trim().toUpperCase() === normalized,
                        );
                        if (exact) {
                          setTransferTargetUsername(exact.username);
                        }
                      }
                    }}
                    placeholder="Tìm hội viên nhận (username / họ tên / SĐT)..."
                    style={{
                      width: '100%',
                      padding: '0.4rem 0.5rem',
                      borderRadius: '5px',
                      border: '1px solid var(--line)',
                      background: 'var(--surface)',
                      color: 'var(--text)',
                      fontSize: '0.78rem',
                      boxSizing: 'border-box',
                    }}
                  />
                  <select
                    value={transferTargetUsername}
                    onChange={(event) => setTransferTargetUsername(event.target.value)}
                    style={{
                      width: '100%',
                      padding: '0.42rem 0.5rem',
                      borderRadius: '5px',
                      border: '1px solid var(--line)',
                      background: 'var(--surface)',
                      color: 'var(--text)',
                      fontSize: '0.8rem',
                    }}
                  >
                    <option value="">
                      {transferRecipientCandidates.length > 0
                        ? `-- Chọn hội viên nhận (${transferRecipientCandidates.length}) --`
                        : 'Không tìm thấy hội viên nhận phù hợp'}
                    </option>
                    {transferRecipientCandidates.map((candidate) => (
                      <option key={candidate.id} value={candidate.username}>
                        {candidate.username}
                        {candidate.fullName && candidate.fullName !== candidate.username
                          ? ` - ${candidate.fullName}`
                          : ''}
                        {` (${formatMoney(candidate.balance)} đ)`}
                      </option>
                    ))}
                  </select>

                  <div style={{ display: 'flex', gap: '0.3rem' }}>
                    <input
                      type="number"
                      min={1000}
                      max={100000000}
                      value={transferAmount}
                      onChange={(event) => setTransferAmount(event.target.value)}
                      placeholder="Số tiền chuyển (tối thiểu 1.000 đ)"
                      style={{
                        flex: 1,
                        padding: '0.4rem 0.5rem',
                        borderRadius: '5px',
                        border: '1px solid var(--line)',
                        background: 'var(--surface)',
                        color: 'var(--text)',
                        fontSize: '0.8rem',
                      }}
                    />
                    <button
                      type="button"
                      onClick={() => void handleTransfer()}
                      disabled={!canSubmitTransfer}
                      style={{
                        background: canSubmitTransfer ? '#0066cc' : 'var(--surface-3)',
                        color: canSubmitTransfer ? '#fff' : 'var(--muted)',
                        border: 'none',
                        padding: '0.4rem 0.8rem',
                        borderRadius: '5px',
                        fontWeight: 600,
                        cursor: canSubmitTransfer ? 'pointer' : 'not-allowed',
                        fontSize: '0.8rem',
                        whiteSpace: 'nowrap',
                      }}
                    >
                      {transferPending ? 'Đang chuyển...' : 'Chuyển tiền'}
                    </button>
                  </div>

                  {isTransferBalanceInsufficient && (
                    <div
                      style={{
                        padding: '0.35rem 0.55rem',
                        borderRadius: '6px',
                        background: '#fef2f2',
                        border: '1px solid #fecaca',
                        color: '#b91c1c',
                        fontSize: '0.75rem',
                        fontWeight: 600,
                      }}
                    >
                      Số dư hiện tại không đủ ({formatMoney(selectedMember.balance)} đ)
                    </div>
                  )}

                  {canSubmitTransfer && (
                    <div
                      style={{
                        padding: '0.35rem 0.55rem',
                        borderRadius: '6px',
                        background: '#eff6ff',
                        border: '1px solid #bfdbfe',
                        color: '#1d4ed8',
                        fontSize: '0.75rem',
                        fontWeight: 600,
                      }}
                    >
                      Chuyển {formatMoney(transferNumericAmount)} đ từ {selectedMember.username} →{' '}
                      {transferTargetUsername} (còn lại:{' '}
                      {formatMoney(Math.max(0, selectedMember.balance - transferNumericAmount))} đ)
                    </div>
                  )}

                  <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.35rem', marginTop: '0.15rem' }}>
                    {TRANSFER_QUICK_AMOUNTS.map((val) => {
                      const isPresetDisabled = !selectedMember.isActive || selectedMember.balance < val;
                      const isPresetSelected = transferAmount === String(val);
                      return (
                        <button
                          type="button"
                          key={val}
                          onClick={() => setTransferAmount(String(val))}
                          disabled={isPresetDisabled}
                          style={{
                            padding: '0.25rem 0.45rem',
                            borderRadius: '4px',
                            border: '1px solid var(--line)',
                            background: isPresetSelected ? '#0066cc' : 'var(--surface-2)',
                            color: isPresetDisabled
                              ? 'var(--muted)'
                              : isPresetSelected
                                ? '#fff'
                                : 'var(--text)',
                            fontSize: '0.72rem',
                            fontWeight: 600,
                            cursor: isPresetDisabled ? 'not-allowed' : 'pointer',
                          }}
                        >
                          {val.toLocaleString('vi-VN')}
                        </button>
                      );
                    })}
                    {selectedMember.balance >= 1000 && (
                      <button
                        type="button"
                        onClick={() => setTransferAmount(allTransferBalanceValue)}
                        disabled={!selectedMember.isActive}
                        style={{
                          padding: '0.25rem 0.5rem',
                          borderRadius: '4px',
                          border: '1px solid var(--line)',
                          background:
                            transferAmount === allTransferBalanceValue
                              ? '#0066cc'
                              : 'var(--surface-2)',
                          color: !selectedMember.isActive
                            ? 'var(--muted)'
                            : transferAmount === allTransferBalanceValue
                              ? '#fff'
                              : '#0066cc',
                          fontSize: '0.72rem',
                          fontWeight: 600,
                          cursor: !selectedMember.isActive ? 'not-allowed' : 'pointer',
                        }}
                      >
                        Tất cả
                      </button>
                    )}
                  </div>
                </div>
              </div>
            </div>
            <div className="modal-footer" style={{ padding: '0.65rem 1rem', display: 'flex', justifyContent: 'flex-end', background: 'var(--surface-2)', borderTop: '1px solid var(--line)' }}>
              <button
                type="button"
                className="btn-secondary"
                onClick={() => setShowDetailModal(false)}
                style={{ padding: '0.35rem 0.85rem', borderRadius: '5px', cursor: 'pointer', border: '1px solid var(--line)', background: 'var(--surface)', color: 'var(--text)', fontSize: '0.8rem' }}
              >
                Đóng
              </button>
            </div>
          </div>
        </div>
      )}
    </main>
  );
}
