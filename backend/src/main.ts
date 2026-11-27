import { ValidationPipe } from '@nestjs/common';
import { NestFactory } from '@nestjs/core';
import { json, urlencoded, static as expressStatic } from 'express';
import type { Request, Response, NextFunction } from 'express';
import * as path from 'path';
import * as fs from 'fs';
import { AppModule } from './app.module';
import { ApiKeyGuard } from './auth/api-key.guard';
import { AlertExceptionFilter } from './common/alert-exception.filter';
import { PrismaService } from './prisma/prisma.service';

async function bootstrap() {
  const app = await NestFactory.create(AppModule);
  app.use(json({ limit: '8mb' }));
  app.use(urlencoded({ extended: true, limit: '8mb' }));
  app.useGlobalPipes(
    new ValidationPipe({
      transform: true,
      whitelist: true,
      forbidNonWhitelisted: true,
    }),
  );
  app.useGlobalGuards(new ApiKeyGuard());
  app.useGlobalFilters(new AlertExceptionFilter(app.get(PrismaService)));
  app.setGlobalPrefix('api/v1');
  app.enableCors({
    origin: true,
    credentials: true,
  });

  const staticCandidates = [
    path.resolve(__dirname, '..', 'admin-dist'),
    path.resolve(__dirname, '..', '..', 'admin', 'dist'),
    path.resolve(process.cwd(), 'admin-dist'),
    path.resolve(process.cwd(), 'admin', 'dist'),
    path.resolve(process.cwd(), '..', 'admin', 'dist'),
  ];
  const webAdminDir = staticCandidates.find((dir) => fs.existsSync(dir) && fs.existsSync(path.join(dir, 'index.html')));

  if (webAdminDir) {
    app.use(expressStatic(webAdminDir));
    app.use((req: Request, res: Response, next: NextFunction) => {
      if (req.method === 'GET' && !req.url.startsWith('/api') && !req.url.startsWith('/socket.io')) {
        return res.sendFile(path.join(webAdminDir, 'index.html'));
      }
      next();
    });
  }

  const port = process.env.PORT ?? 3000;
  await app.listen(port, '0.0.0.0');
}
bootstrap();
