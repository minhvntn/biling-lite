import { Body, Controller, Get, Param, Post, Query } from '@nestjs/common';
import { CommandsService } from './commands.service';
import { RequestCommandDto } from './dto/request-command.dto';
import { NotifyPcDto } from './dto/notify-pc.dto';
import { GuestOpenDto } from './dto/guest-open.dto';
import { UploadPcScreenshotDto } from './dto/upload-pc-screenshot.dto';
import { UploadPcLiveFrameDto } from './dto/upload-pc-live-frame.dto';
import { RemoteInputDto } from './dto/remote-input.dto';
import { WakePcDto } from './dto/wake-pc.dto';
import { ReportCleanRamResultDto } from './dto/report-clean-ram-result.dto';

@Controller()
export class CommandsController {
  constructor(private readonly commandsService: CommandsService) {}

  @Post('pcs/:pcId/open')
  async openPc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createOpenCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/admin-login')
  async adminLoginPc(
    @Param('pcId') pcId: string,
    @Body() body: RequestCommandDto,
  ) {
    return this.commandsService.createAdminLoginCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/guest-open')
  async openGuestPc(@Param('pcId') pcId: string, @Body() body: GuestOpenDto) {
    return this.commandsService.createGuestOpenCommand(
      pcId,
      body.amount,
      body.requestedBy,
    );
  }

  @Post('pcs/:pcId/guest-prepaid')
  async configureGuestPrepaid(
    @Param('pcId') pcId: string,
    @Body() body: GuestOpenDto,
  ) {
    return this.commandsService.configureGuestPrepaid(
      pcId,
      body.amount,
      body.requestedBy,
    );
  }

  @Post('pcs/:pcId/lock')
  async lockPc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createLockCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/restart')
  async restartPc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createRestartCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/shutdown')
  async shutdownPc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createShutdownCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/wake')
  async wakePc(@Param('pcId') pcId: string, @Body() body: WakePcDto) {
    return this.commandsService.wakePc(
      pcId,
      body.macAddress,
      body.broadcastAddress,
      body.requestedBy,
    );
  }

  @Post('pcs/:pcId/close-apps')
  async closeApps(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createCloseAppsCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/pause')
  async pausePc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createPauseCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/resume')
  async resumePc(@Param('pcId') pcId: string, @Body() body: RequestCommandDto) {
    return this.commandsService.createResumeCommand(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/notify')
  async notifyPc(@Param('pcId') pcId: string, @Body() body: NotifyPcDto) {
    return this.commandsService.notifyPc(pcId, body.message, body.requestedBy);
  }

  @Post('pcs/:pcId/capture-screenshot')
  async requestCaptureScreenshot(
    @Param('pcId') pcId: string,
    @Body() body: RequestCommandDto,
  ) {
    return this.commandsService.requestPcScreenshot(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/screenshot-upload')
  async uploadPcScreenshot(
    @Param('pcId') pcId: string,
    @Body() body: UploadPcScreenshotDto,
  ) {
    return this.commandsService.uploadPcScreenshot(pcId, body);
  }

  @Get('pcs/:pcId/latest-screenshot')
  async getLatestScreenshot(
    @Param('pcId') pcId: string,
    @Query('requestId') requestId?: string,
  ) {
    return this.commandsService.getLatestPcScreenshot(pcId, requestId);
  }

  @Post('pcs/:pcId/request-live-frame')
  async requestLiveFrame(
    @Param('pcId') pcId: string,
    @Body() body: RequestCommandDto,
  ) {
    return this.commandsService.requestPcLiveFrame(pcId, body.requestedBy, {
      maxWidth: body.maxWidth,
      jpegQuality: body.jpegQuality,
    });
  }

  @Post('pcs/:pcId/live-frame-upload')
  async uploadLiveFrame(
    @Param('pcId') pcId: string,
    @Body() body: UploadPcLiveFrameDto,
  ) {
    return this.commandsService.uploadPcLiveFrame(pcId, body);
  }

  @Get('pcs/:pcId/latest-live-frame')
  async getLatestLiveFrame(
    @Param('pcId') pcId: string,
    @Query('requestId') requestId?: string,
  ) {
    return this.commandsService.getLatestPcLiveFrame(pcId, requestId);
  }

  @Post('pcs/:pcId/remote-input')
  async sendRemoteInput(
    @Param('pcId') pcId: string,
    @Body() body: RemoteInputDto,
  ) {
    return this.commandsService.sendRemoteInput(pcId, body);
  }

  @Post('pcs/:pcId/request-running-apps')
  async requestRunningApps(
    @Param('pcId') pcId: string,
    @Body() body: RequestCommandDto,
  ) {
    return this.commandsService.requestRunningApps(pcId, body.requestedBy);
  }

  @Post('pcs/:pcId/running-apps-upload')
  async uploadRunningApps(
    @Param('pcId') pcId: string,
    @Body() body: { requestId: string; apps: Array<{ pid: number; name: string; title: string }> },
  ) {
    return this.commandsService.uploadRunningApps(pcId, body);
  }

  @Get('pcs/:pcId/latest-running-apps')
  async getLatestRunningApps(
    @Param('pcId') pcId: string,
    @Query('requestId') requestId?: string,
  ) {
    return this.commandsService.getLatestRunningApps(pcId, requestId);
  }

  @Post('pcs/:pcId/kill-process')
  async killProcess(
    @Param('pcId') pcId: string,
    @Body() body: { pid: number; name: string },
  ) {
    return this.commandsService.killProcess(pcId, body);
  }

  @Post('pcs/:pcId/clean-ram')
  async requestCleanRam(
    @Param('pcId') pcId: string,
    @Body() body: RequestCommandDto,
  ) {
    return this.commandsService.requestPcCleanRam(pcId, body?.requestedBy);
  }

  @Post('pcs/agent/:agentId/clean-ram-result')
  async reportCleanRamResultByAgent(
    @Param('agentId') agentId: string,
    @Body() body: ReportCleanRamResultDto,
  ) {
    return this.commandsService.reportPcCleanRamResultByAgent(agentId, body);
  }

  @Post('pcs/:pcId/clean-ram-result')
  async reportCleanRamResult(
    @Param('pcId') pcId: string,
    @Body() body: ReportCleanRamResultDto,
  ) {
    return this.commandsService.reportPcCleanRamResult(pcId, body);
  }

  @Get('commands/:commandId')
  async getCommand(@Param('commandId') commandId: string) {
    return this.commandsService.getCommandById(commandId);
  }
}
