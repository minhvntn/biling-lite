import { Module } from '@nestjs/common';
import { PrismaModule } from '../prisma/prisma.module';
import { MembersController } from './members.controller';
import { MembersService } from './members.service';
import { MemberFinancialService } from './member-financial.service';
import { MemberGamificationService } from './member-gamification.service';
import { GcafeSyncService } from './gcafe-sync.service';
import { RealtimeModule } from '../realtime/realtime.module';
import { PushNotificationsModule } from '../push-notifications/push-notifications.module';
import { PcsModule } from '../pcs/pcs.module';

@Module({
  imports: [PrismaModule, RealtimeModule, PushNotificationsModule, PcsModule],
  controllers: [MembersController],
  providers: [
    MembersService,
    MemberFinancialService,
    MemberGamificationService,
    GcafeSyncService,
  ],
  exports: [
    MembersService,
    MemberFinancialService,
    MemberGamificationService,
    GcafeSyncService,
  ],
})
export class MembersModule {}
