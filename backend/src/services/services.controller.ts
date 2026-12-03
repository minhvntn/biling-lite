import { Body, Controller, Get, Param, Patch, Post, Query, Delete } from '@nestjs/common';
import { CancelPcServiceOrdersDto } from './dto/cancel-pc-service-orders.dto';
import { CreatePcServiceOrderDto } from './dto/create-pc-service-order.dto';
import { CreateServiceItemDto } from './dto/create-service-item.dto';
import { PayPcServiceOrdersDto } from './dto/pay-pc-service-orders.dto';
import { UpdateServiceItemDto } from './dto/update-service-item.dto';
import { ServicesService } from './services.service';

@Controller('services')
export class ServicesController {
  constructor(private readonly servicesService: ServicesService) {}

  @Get('items')
  async getServiceItems(@Query('includeInactive') includeInactive?: string) {
    return this.servicesService.getServiceItems({
      includeInactive: includeInactive === 'true',
    });
  }

  @Post('items')
  async createServiceItem(@Body() payload: CreateServiceItemDto) {
    return this.servicesService.createServiceItem(payload);
  }

  @Patch('items/:serviceItemId')
  async updateServiceItem(
    @Param('serviceItemId') serviceItemId: string,
    @Body() payload: UpdateServiceItemDto,
  ) {
    return this.servicesService.updateServiceItem(serviceItemId, payload);
  }

  @Delete('items/:serviceItemId')
  async deleteServiceItem(@Param('serviceItemId') serviceItemId: string) {
    return this.servicesService.deleteServiceItem(serviceItemId);
  }

  @Get('pcs/:pcId/orders')
  async getPcServiceOrders(
    @Param('pcId') pcId: string,
    @Query('limit') limit?: string,
  ) {
    const numericLimit = Number(limit);
    return this.servicesService.getPcServiceOrders(pcId, numericLimit);
  }

  @Post('pcs/:pcId/orders')
  async createPcServiceOrder(
    @Param('pcId') pcId: string,
    @Body() payload: CreatePcServiceOrderDto,
  ) {
    return this.servicesService.createPcServiceOrder(pcId, payload);
  }

  @Post('pcs/:pcId/orders/cancel')
  async cancelPcServiceOrders(
    @Param('pcId') pcId: string,
    @Body() payload: CancelPcServiceOrdersDto,
  ) {
    return this.servicesService.cancelPcServiceOrders(pcId, payload);
  }

  @Post('pcs/:pcId/orders/acknowledge')
  async acknowledgePcServiceOrders(
    @Param('pcId') pcId: string,
    @Body() payload: { orderIds?: string[]; sessionId?: string | null; requestedBy?: string },
  ) {
    return this.servicesService.acknowledgePcServiceOrders(pcId, payload);
  }

  @Post('pcs/:pcId/orders/pay')
  async payPcServiceOrders(
    @Param('pcId') pcId: string,
    @Body() payload: PayPcServiceOrdersDto,
  ) {
    return this.servicesService.payPcServiceOrders(pcId, payload);
  }

  @Post('client/:agentId/orders/pay-by-balance')
  async payClientServiceOrdersByVipBalance(
    @Param('agentId') agentId: string,
    @Body() payload: { memberId?: string },
  ) {
    return this.servicesService.payClientServiceOrdersByVipBalance(agentId, payload);
  }

  @Post('client/:agentId/vip-logout-check')
  async checkVipLogoutEligibility(
    @Param('agentId') agentId: string,
    @Body() payload: { memberId?: string },
  ) {
    return this.servicesService.checkVipLogoutEligibility(agentId, payload);
  }
}
