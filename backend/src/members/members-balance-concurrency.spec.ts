import { BadRequestException } from '@nestjs/common';
import { MembersService } from './members.service';
import { PrismaService } from '../prisma/prisma.service';

describe('MembersService - FIN-02 Balance Concurrency Protection', () => {
  let service: MembersService;
  let mockPrisma: any;
  let mockTx: any;

  const now = new Date();

  beforeEach(() => {
    mockTx = {
      member: {
        findUnique: jest.fn(),
        findFirst: jest.fn(),
        findUniqueOrThrow: jest.fn(),
        update: jest.fn(),
        updateMany: jest.fn(),
      },
      memberTransaction: {
        create: jest.fn().mockResolvedValue({
          id: 'tx-1',
          createdAt: now,
          updatedAt: now,
        }),
        createMany: jest.fn().mockResolvedValue({ count: 2 }),
      },
      eventLog: {
        create: jest.fn().mockResolvedValue({ id: 'ev-1' }),
        findUnique: jest.fn(),
        update: jest.fn().mockResolvedValue({ id: 'ev-1' }),
      },
      loyaltyRankConfig: {
        findMany: jest.fn().mockResolvedValue([]),
      },
      appSetting: {
        findUnique: jest.fn().mockResolvedValue(null),
      },
      pcGroup: {
        findFirst: jest.fn().mockResolvedValue(null),
      },
    };

    mockPrisma = {
      $transaction: jest.fn(async (cb: (tx: any) => Promise<any>) => cb(mockTx)),
      member: mockTx.member,
      eventLog: mockTx.eventLog,
      pc: {
        findMany: jest.fn().mockResolvedValue([]),
        findFirst: jest.fn().mockResolvedValue(null),
      },
      session: {
        findFirst: jest.fn().mockResolvedValue(null),
      },
    };

    // Instantiate MembersService with mock dependencies
    service = new MembersService(
      mockPrisma as PrismaService,
      { get: jest.fn() } as any,
      { emitToAll: jest.fn(), emitToAgent: jest.fn() } as any,
      {} as any,
      {} as any,
    );
  });

  describe('transferBalance concurrency protection', () => {
    it('aborts transfer and does not credit target if source updateMany fails (race condition)', async () => {
      // Source member initially has 50,000
      mockTx.member.findUnique.mockResolvedValueOnce({
        id: 'source-id',
        username: 'SOURCE_USER',
        balance: 50000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      // Target member exists
      mockTx.member.findFirst.mockResolvedValueOnce({
        id: 'target-id',
        username: 'TARGET_USER',
        balance: 10000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      // Simulate race condition: another concurrent transaction spent the money,
      // so updateMany with { balance: { gte: 50000 } } affected 0 rows
      mockTx.member.updateMany.mockResolvedValueOnce({ count: 0 });

      await expect(
        service.transferBalance('source-id', {
          amount: 50000,
          targetUsername: 'TARGET_USER',
          note: 'Chuyen het tien',
        }),
      ).rejects.toThrow(BadRequestException);

      // Verify source update was attempted with atomic gte constraint
      expect(mockTx.member.updateMany).toHaveBeenCalledWith({
        where: { id: 'source-id', balance: { gte: 50000 } },
        data: { balance: { decrement: 50000 } },
      });

      // Target must NOT receive any increment because transaction threw error
      expect(mockTx.member.update).not.toHaveBeenCalledWith(
        expect.objectContaining({ where: { id: 'target-id' } }),
      );
    });

    it('successfully transfers when balance is sufficient and atomic update succeeds', async () => {
      mockTx.member.findUnique.mockResolvedValueOnce({
        id: 'source-id',
        username: 'SOURCE_USER',
        balance: 50000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      mockTx.member.findFirst.mockResolvedValueOnce({
        id: 'target-id',
        username: 'TARGET_USER',
        balance: 10000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      // Atomic update succeeds: count = 1
      mockTx.member.updateMany.mockResolvedValueOnce({ count: 1 });
      mockTx.member.findUniqueOrThrow.mockResolvedValueOnce({
        id: 'source-id',
        username: 'SOURCE_USER',
        balance: 30000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });
      mockTx.member.update.mockResolvedValueOnce({
        id: 'target-id',
        username: 'TARGET_USER',
        balance: 30000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      const res = await service.transferBalance('source-id', {
        amount: 20000,
        targetUsername: 'TARGET_USER',
      });

      expect(res).toBeDefined();
      expect(mockTx.member.updateMany).toHaveBeenCalledWith({
        where: { id: 'source-id', balance: { gte: 20000 } },
        data: { balance: { decrement: 20000 } },
      });
      expect(mockTx.member.update).toHaveBeenCalledWith({
        where: { id: 'target-id' },
        data: { balance: { increment: 20000 } },
      });
    });
  });

  describe('adjustBalance negative deduction concurrency protection', () => {
    it('aborts negative adjustment if updateMany count is 0 (concurrent balance deduction)', async () => {
      mockTx.member.findUnique.mockResolvedValueOnce({
        id: 'member-1',
        username: 'USER1',
        balance: 10000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      // Another transaction reduced balance before our update executed
      mockTx.member.updateMany.mockResolvedValueOnce({ count: 0 });

      await expect(
        service.adjustBalance('member-1', {
          amountDelta: -10000,
          note: 'Tru tien',
        }),
      ).rejects.toThrow(BadRequestException);

      expect(mockTx.member.updateMany).toHaveBeenCalledWith({
        where: { id: 'member-1', balance: { gte: 10000 } },
        data: { balance: { increment: -10000 } },
      });
    });
  });

  describe('approveWithdrawRequest concurrency protection', () => {
    it('aborts approval if member balance was drained concurrently (updateMany count = 0)', async () => {
      mockTx.eventLog.findUnique.mockResolvedValueOnce({
        id: 'req-1',
        eventType: 'member.withdraw.requested',
        payload: {
          memberId: 'member-1',
          username: 'USER1',
          fullName: 'Nguyen Van A',
          requestedAt: new Date().toISOString(),
          createdBy: 'client.member.withdraw',
          amount: 20000,
          status: 'PENDING',
        },
      });

      mockTx.member.findUnique.mockResolvedValueOnce({
        id: 'member-1',
        username: 'USER1',
        balance: 20000,
        isActive: true,
        createdAt: now,
        updatedAt: now,
      });

      // Race condition: balance was consumed by session play right before admin clicked approve
      mockTx.member.updateMany.mockResolvedValueOnce({ count: 0 });

      await expect(
        service.approveWithdrawRequest('req-1', { approvedBy: 'admin' }),
      ).rejects.toThrow(BadRequestException);

      expect(mockTx.member.updateMany).toHaveBeenCalledWith({
        where: { id: 'member-1', balance: { gte: 20000 } },
        data: { balance: { decrement: 20000 } },
      });
    });
  });
});
