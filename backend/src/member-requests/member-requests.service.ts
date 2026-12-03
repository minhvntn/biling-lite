import {
  BadRequestException,
  Injectable,
  Logger,
  NotFoundException,
  OnModuleInit,
} from '@nestjs/common';
import { randomUUID } from 'crypto';
import { PrismaService } from '../prisma/prisma.service';
import { RealtimeService } from '../realtime/realtime.service';

export type MemberRequestCategory =
  | 'NEW_GAME'
  | 'UPDATE_GAME'
  | 'SOFTWARE'
  | 'HARDWARE_ISSUE'
  | 'OTHER';

export type MemberRequestStatus =
  | 'PENDING'
  | 'IN_PROGRESS'
  | 'COMPLETED'
  | 'REJECTED';

export interface MemberRequestRecord {
  id: string;
  pcId: string | null;
  pcName: string;
  agentId: string;
  memberId: string | null;
  memberUsername: string;
  category: MemberRequestCategory;
  title: string;
  description: string | null;
  status: MemberRequestStatus;
  adminNote: string | null;
  handledBy: string | null;
  handledAt: string | null;
  createdAt: string;
  updatedAt: string;
}

interface RawMemberRequestRow {
  id: string;
  pc_id: string | null;
  pc_name: string;
  agent_id: string;
  member_id: string | null;
  member_username: string;
  category: string;
  title: string;
  description: string | null;
  status: string;
  admin_note: string | null;
  handled_by: string | null;
  handled_at: Date | null;
  created_at: Date;
  updated_at: Date;
}

const VALID_CATEGORIES = new Set<MemberRequestCategory>([
  'NEW_GAME',
  'UPDATE_GAME',
  'SOFTWARE',
  'HARDWARE_ISSUE',
  'OTHER',
]);

const VALID_STATUSES = new Set<MemberRequestStatus>([
  'PENDING',
  'IN_PROGRESS',
  'COMPLETED',
  'REJECTED',
]);

@Injectable()
export class MemberRequestsService implements OnModuleInit {
  private readonly logger = new Logger(MemberRequestsService.name);
  private readonly cooldownMap = new Map<string, number>();
  private tableReady = false;
  private static readonly COOLDOWN_MS = 25_000;

  constructor(
    private readonly prisma: PrismaService,
    private readonly realtime: RealtimeService,
  ) {}

  async onModuleInit() {
    try {
      await this.ensureTableExists();
    } catch (err) {
      this.logger.warn(
        `Could not initialize member_requests table on startup: ${(err as Error)?.message ?? err}`,
      );
    }
  }

  private async ensureTableExists(): Promise<void> {
    if (this.tableReady) {
      return;
    }

    await this.prisma.$executeRawUnsafe(`
      CREATE TABLE IF NOT EXISTS member_requests (
        id UUID PRIMARY KEY,
        pc_id VARCHAR(100),
        pc_name VARCHAR(120) NOT NULL DEFAULT '-',
        agent_id VARCHAR(100) NOT NULL DEFAULT '',
        member_id VARCHAR(100),
        member_username VARCHAR(120) NOT NULL DEFAULT 'Khách',
        category VARCHAR(40) NOT NULL DEFAULT 'NEW_GAME',
        title VARCHAR(200) NOT NULL,
        description TEXT,
        status VARCHAR(30) NOT NULL DEFAULT 'PENDING',
        admin_note TEXT,
        handled_by VARCHAR(100),
        handled_at TIMESTAMPTZ,
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
      );
    `);

    await this.prisma.$executeRawUnsafe(`
      CREATE INDEX IF NOT EXISTS idx_member_requests_status
      ON member_requests (status);
    `);
    await this.prisma.$executeRawUnsafe(`
      CREATE INDEX IF NOT EXISTS idx_member_requests_created_at
      ON member_requests (created_at DESC);
    `);
    await this.prisma.$executeRawUnsafe(`
      CREATE INDEX IF NOT EXISTS idx_member_requests_agent_id
      ON member_requests (agent_id);
    `);
    await this.prisma.$executeRawUnsafe(`
      CREATE INDEX IF NOT EXISTS idx_member_requests_member_id
      ON member_requests (member_id);
    `);

    this.tableReady = true;
  }

  private toRecord(row: RawMemberRequestRow): MemberRequestRecord {
    const category = VALID_CATEGORIES.has(row.category as MemberRequestCategory)
      ? (row.category as MemberRequestCategory)
      : 'OTHER';
    const status = VALID_STATUSES.has(row.status as MemberRequestStatus)
      ? (row.status as MemberRequestStatus)
      : 'PENDING';

    return {
      id: row.id,
      pcId: row.pc_id,
      pcName: row.pc_name || '-',
      agentId: row.agent_id || '',
      memberId: row.member_id,
      memberUsername: row.member_username || 'Khách',
      category,
      title: row.title,
      description: row.description,
      status,
      adminNote: row.admin_note,
      handledBy: row.handled_by,
      handledAt: row.handled_at ? new Date(row.handled_at).toISOString() : null,
      createdAt: new Date(row.created_at).toISOString(),
      updatedAt: new Date(row.updated_at).toISOString(),
    };
  }

  async createRequest(payload: {
    agentId?: string;
    pcName?: string;
    memberId?: string | null;
    memberUsername?: string | null;
    category?: string;
    title?: string;
    description?: string | null;
  }) {
    await this.ensureTableExists();

    const title = (payload.title ?? '').trim();
    if (title.length < 2) {
      throw new BadRequestException('Vui lòng nhập tên game / tiêu đề yêu cầu (ít nhất 2 ký tự).');
    }
    if (title.length > 200) {
      throw new BadRequestException('Tiêu đề yêu cầu tối đa 200 ký tự.');
    }

    const description = (payload.description ?? '').trim().slice(0, 1000) || null;
    const rawCat = (payload.category ?? 'NEW_GAME').trim().toUpperCase() as MemberRequestCategory;
    const category: MemberRequestCategory = VALID_CATEGORIES.has(rawCat) ? rawCat : 'OTHER';

    const agentId = (payload.agentId ?? '').trim();
    const memberId = payload.memberId?.trim() || null;

    // Anti-spam cooldown per client PC / member
    const cooldownKey = agentId || memberId || 'anonymous';
    const nowMs = Date.now();
    const lastMs = this.cooldownMap.get(cooldownKey) ?? 0;
    const remainingMs = MemberRequestsService.COOLDOWN_MS - (nowMs - lastMs);
    if (remainingMs > 0) {
      const waitSec = Math.ceil(remainingMs / 1000);
      throw new BadRequestException(
        `Bạn vừa gửi yêu cầu. Vui lòng đợi ${waitSec} giây trước khi gửi tiếp.`,
      );
    }

    let pcId: string | null = null;
    let pcName = (payload.pcName ?? '').trim();

    if (agentId) {
      const pc = await this.prisma.pc.findUnique({
        where: { agentId },
        select: { id: true, name: true },
      });
      if (pc) {
        pcId = pc.id;
        if (!pcName) {
          pcName = pc.name;
        }
      }
    }
    if (!pcName) {
      pcName = agentId || 'Máy trạm';
    }

    let memberUsername = (payload.memberUsername ?? '').trim();
    if (!memberUsername && memberId) {
      const member = await this.prisma.member.findUnique({
        where: { id: memberId },
        select: { username: true },
      });
      if (member) {
        memberUsername = member.username;
      }
    }
    if (!memberUsername) {
      memberUsername = 'Khách';
    }

    const id = randomUUID();
    const rows = await this.prisma.$queryRaw<RawMemberRequestRow[]>`
      INSERT INTO member_requests (
        id, pc_id, pc_name, agent_id, member_id, member_username,
        category, title, description, status, created_at, updated_at
      )
      VALUES (
        ${id}::uuid, ${pcId}, ${pcName}, ${agentId}, ${memberId}, ${memberUsername},
        ${category}, ${title}, ${description}, 'PENDING', NOW(), NOW()
      )
      RETURNING *
    `;

    this.cooldownMap.set(cooldownKey, nowMs);
    const record = this.toRecord(rows[0]);

    this.realtime.emitToAll('member.request.created', record);

    return {
      item: record,
      serverTime: new Date().toISOString(),
    };
  }

  async listRequests(query?: {
    status?: string;
    category?: string;
    search?: string;
    limit?: number;
  }) {
    await this.ensureTableExists();

    const statusFilter = (query?.status ?? 'ALL').trim().toUpperCase();
    const categoryFilter = (query?.category ?? 'ALL').trim().toUpperCase();
    const search = (query?.search ?? '').trim();
    const safeLimit = Math.min(Math.max(Number(query?.limit) || 200, 10), 500);

    const conditions: string[] = [];
    const params: unknown[] = [];

    if (statusFilter && statusFilter !== 'ALL' && VALID_STATUSES.has(statusFilter as MemberRequestStatus)) {
      params.push(statusFilter);
      conditions.push(`status = $${params.length}`);
    }

    if (categoryFilter && categoryFilter !== 'ALL' && VALID_CATEGORIES.has(categoryFilter as MemberRequestCategory)) {
      params.push(categoryFilter);
      conditions.push(`category = $${params.length}`);
    }

    if (search) {
      params.push(`%${search}%`);
      const p = `$${params.length}`;
      conditions.push(
        `(title ILIKE ${p} OR COALESCE(description, '') ILIKE ${p} OR pc_name ILIKE ${p} OR member_username ILIKE ${p} OR COALESCE(admin_note, '') ILIKE ${p})`,
      );
    }

    const whereSql = conditions.length > 0 ? `WHERE ${conditions.join(' AND ')}` : '';
    params.push(safeLimit);
    const limitPlaceholder = `$${params.length}`;

    const rows = await this.prisma.$queryRawUnsafe<RawMemberRequestRow[]>(
      `SELECT * FROM member_requests ${whereSql} ORDER BY CASE WHEN status = 'PENDING' THEN 0 WHEN status = 'IN_PROGRESS' THEN 1 ELSE 2 END, created_at DESC LIMIT ${limitPlaceholder}`,
      ...params,
    );

    const countRows = await this.prisma.$queryRaw<{ status: string; cnt: number }[]>`
      SELECT status, CAST(COUNT(*) AS INTEGER) AS cnt
      FROM member_requests
      GROUP BY status
    `;

    let pending = 0;
    let inProgress = 0;
    let completed = 0;
    let rejected = 0;
    for (const r of countRows) {
      if (r.status === 'PENDING') pending = r.cnt;
      else if (r.status === 'IN_PROGRESS') inProgress = r.cnt;
      else if (r.status === 'COMPLETED') completed = r.cnt;
      else if (r.status === 'REJECTED') rejected = r.cnt;
    }

    return {
      items: rows.map((row) => this.toRecord(row)),
      counts: {
        pending,
        inProgress,
        completed,
        rejected,
        total: pending + inProgress + completed + rejected,
      },
      serverTime: new Date().toISOString(),
    };
  }

  async listMyRequests(agentId?: string, memberId?: string) {
    await this.ensureTableExists();

    const cleanMemberId = (memberId ?? '').trim();
    const cleanAgentId = (agentId ?? '').trim();

    if (!cleanMemberId && !cleanAgentId) {
      return { items: [], serverTime: new Date().toISOString() };
    }

    let rows: RawMemberRequestRow[];
    if (cleanMemberId) {
      rows = await this.prisma.$queryRaw<RawMemberRequestRow[]>`
        SELECT * FROM member_requests
        WHERE member_id = ${cleanMemberId}
        ORDER BY created_at DESC
        LIMIT 25
      `;
    } else {
      rows = await this.prisma.$queryRaw<RawMemberRequestRow[]>`
        SELECT * FROM member_requests
        WHERE agent_id = ${cleanAgentId}
        ORDER BY created_at DESC
        LIMIT 25
      `;
    }

    return {
      items: rows.map((row) => this.toRecord(row)),
      serverTime: new Date().toISOString(),
    };
  }

  async updateRequest(
    id: string,
    payload: {
      status?: string;
      adminNote?: string | null;
      handledBy?: string | null;
    },
  ) {
    await this.ensureTableExists();

    const cleanId = id.trim();
    const existing = await this.prisma.$queryRaw<RawMemberRequestRow[]>`
      SELECT * FROM member_requests WHERE id = ${cleanId}::uuid LIMIT 1
    `;
    if (existing.length === 0) {
      throw new NotFoundException('Không tìm thấy yêu cầu.');
    }

    const current = existing[0];
    const nextStatusRaw = (payload.status ?? current.status).trim().toUpperCase() as MemberRequestStatus;
    if (!VALID_STATUSES.has(nextStatusRaw)) {
      throw new BadRequestException('Trạng thái yêu cầu không hợp lệ.');
    }

    const nextAdminNote =
      payload.adminNote !== undefined
        ? (payload.adminNote?.trim().slice(0, 500) || null)
        : current.admin_note;
    const handledBy = payload.handledBy?.trim() || 'Admin';

    const updated = await this.prisma.$queryRaw<RawMemberRequestRow[]>`
      UPDATE member_requests
      SET
        status = ${nextStatusRaw},
        admin_note = ${nextAdminNote},
        handled_by = ${handledBy},
        handled_at = NOW(),
        updated_at = NOW()
      WHERE id = ${cleanId}::uuid
      RETURNING *
    `;

    const record = this.toRecord(updated[0]);
    this.realtime.emitToAll('member.request.updated', record);
    if (record.agentId) {
      this.realtime.emitToAgent(record.agentId, 'member.request.updated', record);
    }

    return {
      item: record,
      serverTime: new Date().toISOString(),
    };
  }

  async deleteRequest(id: string) {
    await this.ensureTableExists();

    const cleanId = id.trim();
    const deleted = await this.prisma.$queryRaw<{ id: string }[]>`
      DELETE FROM member_requests WHERE id = ${cleanId}::uuid RETURNING id
    `;
    if (deleted.length === 0) {
      throw new NotFoundException('Không tìm thấy yêu cầu.');
    }

    this.realtime.emitToAll('member.request.deleted', { id: cleanId });
    return { deleted: true, id: cleanId };
  }

  async clearCompletedRequests() {
    await this.ensureTableExists();

    const deleted = await this.prisma.$queryRaw<{ id: string }[]>`
      DELETE FROM member_requests
      WHERE status IN ('COMPLETED', 'REJECTED')
      RETURNING id
    `;

    this.realtime.emitToAll('member.request.deleted', { cleared: deleted.length });
    return { deletedCount: deleted.length };
  }
}
