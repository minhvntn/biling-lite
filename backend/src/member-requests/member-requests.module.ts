import { Module } from '@nestjs/common';
import { PrismaModule } from '../prisma/prisma.module';
import { RealtimeModule } from '../realtime/realtime.module';
import { MemberRequestsController } from './member-requests.controller';
import { MemberRequestsService } from './member-requests.service';

@Module({
  imports: [PrismaModule, RealtimeModule],
  controllers: [MemberRequestsController],
  providers: [MemberRequestsService],
  exports: [MemberRequestsService],
})
export class MemberRequestsModule {}
