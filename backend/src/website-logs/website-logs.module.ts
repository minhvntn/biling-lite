import { Module } from '@nestjs/common';
import { RealtimeModule } from '../realtime/realtime.module';
import { WebsiteLogsController } from './website-logs.controller';
import { WebsiteLogsService } from './website-logs.service';

@Module({
  imports: [RealtimeModule],
  controllers: [WebsiteLogsController],
  providers: [WebsiteLogsService],
  exports: [WebsiteLogsService],
})
export class WebsiteLogsModule {}

