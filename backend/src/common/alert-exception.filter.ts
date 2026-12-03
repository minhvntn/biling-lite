import {
  ArgumentsHost,
  Catch,
  ExceptionFilter,
  HttpException,
  HttpStatus,
} from '@nestjs/common';
import { EventSource } from '@prisma/client';
import type { Request, Response } from 'express';
import { PrismaService } from '../prisma/prisma.service';
import { sendTelegramAlertIfEnabled } from '../settings/settings-telegram.service';

@Catch()
export class AlertExceptionFilter implements ExceptionFilter {
  private readonly securityHitBuckets = new Map<string, number[]>();
  private readonly lastErrorLoggedAt = new Map<string, number>();

  constructor(private readonly prisma: PrismaService) {}

  catch(exception: unknown, host: ArgumentsHost) {
    if (host.getType() !== 'http') {
      throw exception;
    }

    const ctx = host.switchToHttp();
    const response = ctx.getResponse<Response>();
    const request = ctx.getRequest<Request>();

    const status =
      exception instanceof HttpException
        ? exception.getStatus()
        : HttpStatus.INTERNAL_SERVER_ERROR;

    const exceptionResponse =
      exception instanceof HttpException ? exception.getResponse() : null;

    const rawMessage =
      exception instanceof Error ? exception.message : 'Internal server error';
    const path = request?.originalUrl || request?.url || 'unknown';
    const method = request?.method || 'UNKNOWN';
    const ip =
      (request?.headers?.['x-forwarded-for'] as string | undefined)
        ?.split(',')[0]
        ?.trim() ||
      request?.ip ||
      request?.socket?.remoteAddress ||
      'unknown';

    // Record security/attack probes (401/403/429 bursts)
    if (status === 401 || status === 403 || status === 429) {
      this.recordSecurityProbe(ip, method, path, status, rawMessage);
    }

    // Record unhandled 5xx backend errors
    if (status >= 500) {
      this.recordServerError(method, path, status, rawMessage);
    }

    if (response.headersSent) {
      return;
    }

    if (exception instanceof HttpException) {
      if (typeof exceptionResponse === 'string') {
        response.status(status).json({
          statusCode: status,
          message: exceptionResponse,
        });
      } else if (exceptionResponse && typeof exceptionResponse === 'object') {
        response.status(status).json(exceptionResponse);
      } else {
        response.status(status).json({
          statusCode: status,
          message: rawMessage,
        });
      }
      return;
    }

    response.status(HttpStatus.INTERNAL_SERVER_ERROR).json({
      statusCode: HttpStatus.INTERNAL_SERVER_ERROR,
      message: 'Internal server error',
    });
  }

  private recordSecurityProbe(
    ip: string,
    method: string,
    path: string,
    status: number,
    message: string,
  ) {
    const now = Date.now();
    const windowMs = 60_000;
    const key = `${ip}|${status}`;
    const hits = (this.securityHitBuckets.get(key) ?? []).filter(
      (t) => now - t <= windowMs,
    );
    hits.push(now);
    this.securityHitBuckets.set(key, hits);

    // Log once when threshold reached (3 hits/min), then every 10 hits
    if (hits.length === 3 || (hits.length > 3 && hits.length % 10 === 0)) {
      void sendTelegramAlertIfEnabled(
        this.prisma,
        'SYSTEM_ERROR',
        `🛡️ <b>Cảnh báo bảo mật / Nghi vấn tấn công</b>\n🌐 IP: <b>${ip}</b>\n📍 ${method} ${path} (HTTP ${status}, ${hits.length} lần/phút)`,
      );
      void this.prisma.eventLog
        .create({
          data: {
            source: EventSource.SERVER,
            eventType: 'security.attack',
            payload: {
              ip,
              method,
              path,
              statusCode: status,
              hitCountInMinute: hits.length,
              message: message.slice(0, 300),
            },
          },
        })
        .catch(() => {});
    }
  }

  private recordServerError(
    method: string,
    path: string,
    status: number,
    message: string,
  ) {
    const now = Date.now();
    const dedupeKey = `${method}|${path}|${status}`;
    const last = this.lastErrorLoggedAt.get(dedupeKey) ?? 0;
    if (now - last < 30_000) {
      return;
    }
    this.lastErrorLoggedAt.set(dedupeKey, now);

    void sendTelegramAlertIfEnabled(
      this.prisma,
      'SYSTEM_ERROR',
      `🚨 <b>Lỗi Backend HTTP ${status}</b>\n📍 ${method} ${path}\n📝 ${message.slice(0, 250)}`,
    );

    void this.prisma.eventLog
      .create({
        data: {
          source: EventSource.SERVER,
          eventType: 'server.error',
          payload: {
            method,
            path,
            statusCode: status,
            message: message.slice(0, 400),
          },
        },
      })
      .catch(() => {});
  }
}
