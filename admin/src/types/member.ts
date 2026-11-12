export type MemberItem = {
  id: string;
  username: string;
  fullName: string;
  phone: string | null;
  identityNumber: string | null;
  balance: number;
  playSeconds: number;
  playHours: number;
  totalTopup: number;
  lastLoginAt?: string | null;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
};

export type MembersResponse = {
  items: MemberItem[];
  total: number;
  serverTime: string;
};

export type MemberTransactionItem = {
  id: string;
  memberId: string;
  type: 'TOPUP' | 'BUY_PLAYTIME' | 'ADJUSTMENT';
  amountDelta: number;
  playSecondsDelta: number;
  createdBy: string;
  note: string | null;
  createdAt: string;
};

export type MemberTransactionsResponse = {
  member: MemberItem;
  items: MemberTransactionItem[];
  total: number;
  serverTime: string;
};

export type CreateMemberPayload = {
  username: string;
  fullName?: string;
  password?: string;
  phone?: string;
  identityNumber?: string;
  referredByCode?: string;
};

export type TopupPayload = {
  amount: number;
  note?: string;
  createdBy?: string;
  ratePerHour?: number;
};

export type TopupPromoTier = {
  minAmount: number;
  bonusRate: number;
};

export type TopupPromoConfig = {
  enabled: boolean;
  tiers: TopupPromoTier[];
  ratePerHour: number;
};

export type BuyHoursPayload = {
  hours: number;
  ratePerHour?: number;
  note?: string;
  createdBy?: string;
};

export type TransferBalancePayload = {
  targetUsername: string;
  amount: number;
  note?: string;
  createdBy?: string;
};

export type TransferBalanceResponse = {
  sourceMember: MemberItem;
  targetMember: MemberItem;
  amount: number;
  transferredAt: string;
};

export type MemberTopupRequestItem = {
  requestId: string;
  memberId: string;
  username: string;
  fullName?: string | null;
  amount: number;
  note?: string | null;
  createdBy: string;
  agentId?: string | null;
  pcId?: string | null;
  pcName?: string | null;
  status: 'PENDING' | 'APPROVED' | 'REJECTED';
  requestedAt: string;
  approvedAt?: string | null;
  approvedBy?: string | null;
  rejectedAt?: string | null;
  rejectedBy?: string | null;
  rejectNote?: string | null;
  processedAmount?: number | null;
  balanceAfterTopup?: number | null;
  transactionId?: string | null;
};

export type MemberTopupPendingListResponse = {
  items: MemberTopupRequestItem[];
  total: number;
  serverTime: string;
};
