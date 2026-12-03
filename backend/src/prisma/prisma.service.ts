import {
  Injectable,
  Logger,
  OnModuleDestroy,
  OnModuleInit,
} from '@nestjs/common';
import { PrismaClient } from '@prisma/client';

@Injectable()
export class PrismaService
  extends PrismaClient
  implements OnModuleInit, OnModuleDestroy
{
  private readonly logger = new Logger(PrismaService.name);
  private reconnectPromise: Promise<void> | null = null;
  private lastWarnAt = 0;

  async onModuleInit(): Promise<void> {
    await this.$connect();
  }

  async onModuleDestroy(): Promise<void> {
    await this.$disconnect();
  }

  isTransientConnectionError(error: unknown): boolean {
    if (!error || typeof error !== 'object') {
      return false;
    }
    const err = error as { code?: string; message?: string };
    const code = typeof err.code === 'string' ? err.code : '';
    const msg = typeof err.message === 'string' ? err.message : '';
    return (
      code === 'P1017' ||
      code === 'P1001' ||
      code === 'P1008' ||
      code === 'P1002' ||
      code === 'P2024' ||
      msg.includes('Server has closed the connection') ||
      msg.includes("Can't reach database server") ||
      msg.includes('Connection terminated unexpectedly') ||
      msg.includes('ECONNRESET') ||
      msg.includes('ECONNREFUSED')
    );
  }

  async handleTransientConnectionError(
    context: string,
    error: unknown,
  ): Promise<boolean> {
    if (!this.isTransientConnectionError(error)) {
      return false;
    }

    const now = Date.now();
    if (now - this.lastWarnAt > 15_000) {
      this.lastWarnAt = now;
      this.logger.warn(
        `[${context}] Mất kết nối tạm thời tới PostgreSQL — đang tự động kết nối lại...`,
      );
    }

    await this.triggerReconnect();
    return true;
  }

  private async triggerReconnect(): Promise<void> {
    if (this.reconnectPromise) {
      return this.reconnectPromise;
    }

    this.reconnectPromise = (async () => {
      try {
        try {
          await this.$disconnect();
        } catch {
          // Ignore disconnect error on already-closed pool
        }
        await this.$connect();
        this.logger.log('Đã kết nối lại PostgreSQL thành công.');
      } catch (err) {
        const msg = err instanceof Error ? err.message : String(err);
        this.logger.warn(`Chưa kết nối lại được PostgreSQL: ${msg}`);
      } finally {
        this.reconnectPromise = null;
      }
    })();

    return this.reconnectPromise;
  }
}
