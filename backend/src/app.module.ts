import { Module } from '@nestjs/common';
import { ConfigModule } from '@nestjs/config';
import { ScheduleModule } from '@nestjs/schedule';
import { AppController } from './app.controller';
import { AppService } from './app.service';
import { PcsModule } from './pcs/pcs.module';
import { SessionsModule } from './sessions/sessions.module';
import { PricingModule } from './pricing/pricing.module';
import { CommandsModule } from './commands/commands.module';
import { AuthAdminModule } from './auth-admin/auth-admin.module';
import { PrismaModule } from './prisma/prisma.module';
import { RealtimeModule } from './realtime/realtime.module';
import { ReportsModule } from './reports/reports.module';
import { MembersModule } from './members/members.module';
import { ServicesModule } from './services/services.module';
import { WebFilterModule } from './web-filter/web-filter.module';
import { WebsiteLogsModule } from './website-logs/website-logs.module';
import { SettingsModule } from './settings/settings.module';
import { CombosModule } from './combos/combos.module';
import { PushNotificationsModule } from './push-notifications/push-notifications.module';
import { MemberRequestsModule } from './member-requests/member-requests.module';

@Module({
  imports: [
    ConfigModule.forRoot({ isGlobal: true }),
    ScheduleModule.forRoot(),
    PrismaModule,
    AuthAdminModule,
    PcsModule,
    MembersModule,
    SessionsModule,
    RealtimeModule,
    CommandsModule,
    ReportsModule,
    PricingModule,
    ServicesModule,
    WebFilterModule,
    WebsiteLogsModule,
    SettingsModule,
    CombosModule,
    PushNotificationsModule,
    MemberRequestsModule,
  ],
  controllers: [AppController],
  providers: [AppService],
})
export class AppModule {}
