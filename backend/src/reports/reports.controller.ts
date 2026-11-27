import { Body, Controller, Delete, Get, Post, Put, Query } from '@nestjs/common';
import { ReportsService } from './reports.service';

@Controller('reports')
export class ReportsController {
  constructor(private readonly reportsService: ReportsService) {}

  @Get('revenue/summary')
  async getRevenueSummary(
    @Query('period') period?: string,
    @Query('date') date?: string,
  ) {
    return this.reportsService.getRevenueSummary(period, date);
  }

  @Get('dashboard')
  async getDashboardStats(@Query('period') period?: string) {
    return this.reportsService.getDashboardStats(period);
  }

  @Get('pc-revenue-stats')
  async getPcRevenueStats(
    @Query('period') period?: string,
    @Query('date') date?: string,
  ) {
    return this.reportsService.getPcRevenueStats(period, date);
  }

  @Get('power-settings')
  async getPowerSettings() {
    return this.reportsService.getPowerSettings();
  }

  @Put('power-settings')
  async savePowerSettings(
    @Body()
    body: {
      electricityPricePerKwh?: number;
      defaultPlayWatts?: number;
      groupWatts?: Array<{ groupId: string; playWatts: number }>;
    },
  ) {
    return this.reportsService.savePowerSettings(body);
  }

  @Get('revenue/daily')
  async getDailyRevenue(@Query('date') date?: string) {
    return this.reportsService.getDailyRevenue(date);
  }

  @Get('transactions')
  async getTransactionsReport(
    @Query('period') period?: string,
    @Query('date') date?: string,
    @Query('includeZeroSessions') includeZeroSessions?: string,
    @Query('type') type?: string,
    @Query('search') search?: string,
  ) {
    return this.reportsService.getTransactionsReport({
      period,
      date,
      includeZeroSessions,
      type,
      search,
    });
  }

  @Get('events/system')
  async getSystemEvents(
    @Query('limit') limit?: string,
    @Query('pcId') pcId?: string,
    @Query('agentId') agentId?: string,
    @Query('source') source?: string,
    @Query('search') search?: string,
  ) {
    return this.reportsService.getSystemEvents({
      limit,
      pcId,
      agentId,
      source,
      search,
    });
  }

  @Get('database/storage')
  async getDatabaseStorage(@Query('days') days?: string) {
    return this.reportsService.getDatabaseStorage(days);
  }

  @Delete('events/system')
  async clearSystemEvents() {
    return this.reportsService.clearSystemEvents();
  }

  @Get('alerts')
  async getAnomalyAlerts(
    @Query('days') days?: string,
    @Query('category') category?: string,
    @Query('severity') severity?: string,
    @Query('search') search?: string,
    @Query('limit') limit?: string,
  ) {
    return this.reportsService.getAnomalyAlerts({
      days,
      category,
      severity,
      search,
      limit,
    });
  }

  @Post('alerts/server-error')
  async logAppServerError(
    @Body()
    body: {
      title?: string;
      message?: string;
      source?: string;
      severity?: string;
    },
  ) {
    return this.reportsService.logAppServerError(body);
  }

  @Get('pc-analytics')
  async getPcAnalytics(@Query('period') period?: string) {
    return this.reportsService.getPcAnalytics(period);
  }

  @Get('tax')
  async getTaxReport(
    @Query('type') type?: string,
    @Query('year') year?: string,
    @Query('month') month?: string,
    @Query('quarter') quarter?: string,
    @Query('startDate') startDate?: string,
    @Query('endDate') endDate?: string,
    @Query('ratio') ratio?: string,
    @Query('vatRate') vatRate?: string,
    @Query('pitRate') pitRate?: string,
    @Query('serviceVatRate') serviceVatRate?: string,
    @Query('servicePitRate') servicePitRate?: string,
  ) {
    return this.reportsService.getTaxReport({
      type,
      year: year ? parseInt(year, 10) : undefined,
      month: month ? parseInt(month, 10) : undefined,
      quarter: quarter ? parseInt(quarter, 10) : undefined,
      startDate,
      endDate,
      ratio: ratio !== undefined && ratio !== '' ? parseFloat(ratio) : undefined,
      vatRate: vatRate !== undefined && vatRate !== '' ? parseFloat(vatRate) : undefined,
      pitRate: pitRate !== undefined && pitRate !== '' ? parseFloat(pitRate) : undefined,
      serviceVatRate:
        serviceVatRate !== undefined && serviceVatRate !== ''
          ? parseFloat(serviceVatRate)
          : undefined,
      servicePitRate:
        servicePitRate !== undefined && servicePitRate !== ''
          ? parseFloat(servicePitRate)
          : undefined,
    });
  }
}
