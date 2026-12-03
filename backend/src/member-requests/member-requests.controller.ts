import {
  Body,
  Controller,
  Delete,
  Get,
  Param,
  Patch,
  Post,
  Query,
} from '@nestjs/common';
import { MemberRequestsService } from './member-requests.service';

@Controller('member-requests')
export class MemberRequestsController {
  constructor(private readonly memberRequestsService: MemberRequestsService) {}

  @Post()
  async createRequest(
    @Body()
    body: {
      agentId?: string;
      pcName?: string;
      memberId?: string | null;
      memberUsername?: string | null;
      category?: string;
      title?: string;
      description?: string | null;
    },
  ) {
    return this.memberRequestsService.createRequest(body);
  }

  @Get()
  async listRequests(
    @Query('status') status?: string,
    @Query('category') category?: string,
    @Query('search') search?: string,
    @Query('limit') limit?: string,
  ) {
    return this.memberRequestsService.listRequests({
      status,
      category,
      search,
      limit: limit ? Number(limit) : undefined,
    });
  }

  @Get('mine')
  async listMyRequests(
    @Query('agentId') agentId?: string,
    @Query('memberId') memberId?: string,
  ) {
    return this.memberRequestsService.listMyRequests(agentId, memberId);
  }

  @Patch(':id')
  async updateRequest(
    @Param('id') id: string,
    @Body()
    body: {
      status?: string;
      adminNote?: string | null;
      handledBy?: string | null;
    },
  ) {
    return this.memberRequestsService.updateRequest(id, body);
  }

  @Delete('completed')
  async clearCompletedRequests() {
    return this.memberRequestsService.clearCompletedRequests();
  }

  @Delete(':id')
  async deleteRequest(@Param('id') id: string) {
    return this.memberRequestsService.deleteRequest(id);
  }
}
