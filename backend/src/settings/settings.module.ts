import { Module } from '@nestjs/common';
import { SettingsController } from './settings.controller';
import { PrismaModule } from '../prisma/prisma.module';
import { RealtimeModule } from '../realtime/realtime.module';
import { SettingsBackupService } from './settings-backup.service';
import { SettingsTelegramService } from './settings-telegram.service';

@Module({
  imports: [PrismaModule, RealtimeModule],
  controllers: [SettingsController],
  providers: [SettingsBackupService, SettingsTelegramService],
  exports: [SettingsTelegramService],
})
export class SettingsModule {}
